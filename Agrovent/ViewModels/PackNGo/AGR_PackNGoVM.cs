using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Agrovent.Infrastructure.Commands;
using Agrovent.Infrastructure.Extensions;
using Agrovent.Services;
using Agrovent.ViewModels.Base;
using Agrovent.Views.Windows;
using AgroventInfrastructure;
using AgroventInfrastructure.Enums;
using AgroventInfrastructure.Interfaces.Components;
using AgroventInfrastructure.Interfaces.Components.Base;
using Microsoft.Extensions.Logging;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using Xarial.XCad.Documents;
using Xarial.XCad.Documents.Enums;
using Xarial.XCad.Documents.Extensions;
using Xarial.XCad.SolidWorks;
using Xarial.XCad.SolidWorks.Documents;

namespace Agrovent.ViewModels.PackNGo
{
    /// <summary>
    /// ViewModel диалога "Pack'n'Go" - расширенная замена штатного Pack and Go SolidWorks.
    /// Строит дерево всех компонентов активной сборки (с сохранением вложенности), позволяет
    /// выбрать галочками, какие компоненты копировать (у не отмеченных в копиях сборок остаётся
    /// ссылка на исходный файл), переименовать любой отмеченный компонент ("Сохранить как",
    /// префикс/суффикс, Найти/Заменить) и пометить его как новый.
    /// Партномер "нового" компонента в копии просто сбрасывается в пустой; "новизна" вычисляется
    /// (см. RecalculateNewState): переименован, помечен "Новый" вручную или изменился кто-то из
    /// детей - поэтому при возврате имени к исходному партномер возвращается сам.
    /// Сам Pack'n'Go НЕ генерирует новые партномера и НЕ создаёт записи Component в БД - состав
    /// сборки в процессе проектирования ещё может измениться, поэтому занимать номер под деталь,
    /// которая, возможно, вообще не попадёт в финальную сборку, не нужно. Реальный партномер
    /// назначается позже, обычной командой "Присвоить новый партномер" (SetNewPartnumberCommand).
    /// Сохранение выполняется в два шага: 1) копирование файлов через нативный
    /// ISldWorks.CopyDocument (см. ExecuteCopyDocument), 2) простановка партномеров (в т.ч. пустых -
    /// для новых) уже в СКОПИРОВАННЫЕ файлы и их сохранение (см. ApplyPartNumbersToCopy) -
    /// исходные документы при этом никогда не изменяются и не сохраняются.
    /// </summary>
    public class AGR_PackNGoVM : BaseViewModel
    {
        private readonly ISwApplication _swApp;
        private readonly ILogger<AGR_PackNGoVM> _logger;

        /// <summary>Все уникальные компоненты дерева (по одному на файл), независимо от того,
        /// сколько раз файл встречается в структуре сборки.</summary>
        public List<AGR_PackNGoComponentVM> AllComponents { get; } = new List<AGR_PackNGoComponentVM>();

        /// <summary>ItemsSource дерева (один корневой узел).</summary>
        public ObservableCollection<AGR_PackNGoNodeVM> Roots { get; } = new ObservableCollection<AGR_PackNGoNodeVM>();

        public AGR_PackNGoNodeVM RootNode { get; }

        /// <summary>Ширины колонок дерева (меняются перетаскиванием границ в заголовке).</summary>
        public AGR_PackNGoColumnsVM Columns { get; } = new AGR_PackNGoColumnsVM();

        /// <summary>Результат диалога: true - пользователь нажал "Сохранить" и сохранение
        /// прошло успешно; false/null - отмена.</summary>
        public bool? DialogResult { get; private set; }

        // path -> общий ComponentVM (один на уникальный файл)
        private readonly Dictionary<string, AGR_PackNGoComponentVM> _componentVMsByPath =
            new Dictionary<string, AGR_PackNGoComponentVM>(StringComparer.OrdinalIgnoreCase);

        // componentVM -> множество ВСЕХ различных родителей (сборок), в которые он прямо входит
        // где-либо в дереве. Используется для каскада отметок вверх и для "новизны".
        private readonly Dictionary<AGR_PackNGoComponentVM, HashSet<AGR_PackNGoComponentVM>> _parentsOf =
            new Dictionary<AGR_PackNGoComponentVM, HashSet<AGR_PackNGoComponentVM>>();

        // componentVM (сборка) -> множество её прямых детей. Каскад отметок вниз и "новизна".
        private readonly Dictionary<AGR_PackNGoComponentVM, HashSet<AGR_PackNGoComponentVM>> _childrenOf =
            new Dictionary<AGR_PackNGoComponentVM, HashSet<AGR_PackNGoComponentVM>>();

        private bool _saveFolderManuallyEdited;

        // Пакетные изменения (каскад отметок, префикс/суффикс) пересчитывают состояние один раз в конце.
        private bool _suspendRecalculate;

        #region CTOR

        public AGR_PackNGoVM(IAGR_BaseComponent rootComponent, ISwApplication swApp,
            ILogger<AGR_PackNGoVM> logger)
        {
            if (rootComponent == null) throw new ArgumentNullException(nameof(rootComponent));
            _swApp = swApp ?? throw new ArgumentNullException(nameof(swApp));
            _logger = logger;

            // Сама сборка (или деталь) тоже присутствует в дереве - корневым узлом.
            var rootVM = GetOrCreateComponentVM(rootComponent);
            RootNode = CreateNode(rootVM, null, 1);

            if (rootComponent.SwDocument is ISwAssembly rootAssembly)
            {
                BuildChildrenFromRepo(rootAssembly.Configurations.Active.Components, RootNode);
            }

            Roots.Add(RootNode);
            RecalculateNewState();

            rootVM.PropertyChanged += RootVM_PropertyChanged;
            SaveFolder = BuildDefaultSaveFolder(rootVM.TargetName);
        }

        #endregion

        #region Построение дерева

        private void BuildChildrenFromRepo(IXComponentRepository repo, AGR_PackNGoNodeVM parentNode)
        {
            List<IXComponent> comps;
            try
            {
                comps = repo.ToList();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Pack'n'Go: не удалось перечислить компоненты сборки.");
                return;
            }

            // Одинаковые файлы среди прямых потомков ЭТОГО узла схлопываются в одну строку с
            // количеством. Один и тот же файл в РАЗНЫХ подсборках остаётся отдельными строками,
            // но все они ссылаются на общий ComponentVM (один на файл), поэтому правки синхронны.
            var order = new List<AGR_PackNGoComponentVM>();
            var groups = new Dictionary<AGR_PackNGoComponentVM, (IXComponent representative, int quantity)>();

            foreach (var xComp in comps)
            {
                try
                {
                    // Пропускаем только погашенные: они не загружены, свойства и состав из них не
                    // прочитать, а файла может уже и не быть. Исключённые из спецификации и envelope
                    // показываем: в целевом изделии их состояние может поменяться, и редактируемая
                    // копия должна быть под рукой.
                    var state = xComp.State;
                    if (state.HasFlag(ComponentState_e.Suppressed)
                        || state.HasFlag(ComponentState_e.SuppressedIdMismatch))
                    {
                        continue;
                    }

                    IAGR_BaseComponent baseComp;
                    try
                    {
                        baseComp = xComp.AGR_BaseComponent();
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, $"Pack'n'Go: не удалось получить компонент {xComp.Name}, пропускаем.");
                        continue;
                    }

                    if (baseComp == null) continue;

                    var componentVM = GetOrCreateComponentVM(baseComp);

                    if (groups.TryGetValue(componentVM, out var existing))
                    {
                        groups[componentVM] = (existing.representative, existing.quantity + 1);
                    }
                    else
                    {
                        groups[componentVM] = (xComp, 1);
                        order.Add(componentVM);
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, $"Pack'n'Go: ошибка обработки компонента {xComp?.Name}, пропускаем.");
                }
            }

            foreach (var componentVM in order)
            {
                var group = groups[componentVM];

                var childNode = CreateNode(componentVM, parentNode, group.quantity);
                parentNode.Children.Add(childNode);

                RegisterParentRelation(parent: parentNode.ComponentVM, child: componentVM);

                // Спускаемся глубже только если это сборка. Структура у всех экземпляров одного
                // файла одинакова, так что достаточно "представителя" группы.
                if (componentVM.ComponentType == AGR_ComponentType_e.Assembly)
                {
                    IXComponentRepository children = null;
                    try
                    {
                        children = group.representative.Children;
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogDebug(ex, $"Pack'n'Go: у компонента {componentVM.Name} нет доступной структуры детей.");
                    }

                    if (children != null)
                    {
                        BuildChildrenFromRepo(children, childNode);
                    }
                }
            }
        }

        private AGR_PackNGoNodeVM CreateNode(AGR_PackNGoComponentVM componentVM, AGR_PackNGoNodeVM parent, int quantity)
        {
            return new AGR_PackNGoNodeVM(componentVM, parent, parent == null ? 0 : parent.Level + 1, quantity)
            {
                Owner = this
            };
        }

        /// <summary>Возвращает уже существующий ComponentVM для этого файла (если он уже встречался
        /// где-то в дереве), либо создаёт новый - ровно один экземпляр на уникальный файл.</summary>
        private AGR_PackNGoComponentVM GetOrCreateComponentVM(IAGR_BaseComponent baseComponent)
        {
            var path = baseComponent.SwDocument?.Path;
            if (string.IsNullOrEmpty(path))
            {
                path = (baseComponent as IAGR_HasFile)?.CurrentModelFilePath;
            }
            if (string.IsNullOrEmpty(path))
            {
                // Крайний случай - без пути. Используем имя, чтобы хотя бы не падать
                // (дедупликация в этом случае не гарантирована).
                path = baseComponent.Name ?? Guid.NewGuid().ToString();
            }

            if (_componentVMsByPath.TryGetValue(path, out var existing))
            {
                return existing;
            }

            var vm = new AGR_PackNGoComponentVM(baseComponent);
            vm.StateChanged += ComponentVM_StateChanged;
            _componentVMsByPath[path] = vm;
            AllComponents.Add(vm);
            return vm;
        }

        private void RegisterParentRelation(AGR_PackNGoComponentVM parent, AGR_PackNGoComponentVM child)
        {
            if (ReferenceEquals(parent, child)) return;

            if (!_parentsOf.TryGetValue(child, out var parents))
            {
                parents = new HashSet<AGR_PackNGoComponentVM>();
                _parentsOf[child] = parents;
            }
            parents.Add(parent);

            if (!_childrenOf.TryGetValue(parent, out var children))
            {
                children = new HashSet<AGR_PackNGoComponentVM>();
                _childrenOf[parent] = children;
            }
            children.Add(child);
        }

        private IEnumerable<AGR_PackNGoComponentVM> ParentsOf(AGR_PackNGoComponentVM comp)
            => _parentsOf.TryGetValue(comp, out var set) ? set : Enumerable.Empty<AGR_PackNGoComponentVM>();

        private IEnumerable<AGR_PackNGoComponentVM> ChildrenOf(AGR_PackNGoComponentVM comp)
            => _childrenOf.TryGetValue(comp, out var set) ? set : Enumerable.Empty<AGR_PackNGoComponentVM>();

        /// <summary>Все компоненты ниже по дереву (без самого comp).</summary>
        private HashSet<AGR_PackNGoComponentVM> DescendantsOf(AGR_PackNGoComponentVM comp)
        {
            var result = new HashSet<AGR_PackNGoComponentVM>();
            var stack = new Stack<AGR_PackNGoComponentVM>(ChildrenOf(comp));
            while (stack.Count > 0)
            {
                var c = stack.Pop();
                if (!result.Add(c)) continue;
                foreach (var d in ChildrenOf(c)) stack.Push(d);
            }
            return result;
        }

        #endregion

        #region Отметки (каскад по дереву)

        /// <summary>
        /// Отметка компонента (общая для всех его вхождений в дерево):
        /// - отметка отмечает всех потомков и всех предков (копию детали иначе никто не будет
        ///   использовать: сборка-родитель без копии ссылается на исходник);
        /// - снятие снимает потомков, кроме тех, что ещё входят в другую отмеченную сборку.
        /// Корень копируется всегда и не снимается.
        /// </summary>
        public void SetChecked(AGR_PackNGoComponentVM comp, bool value)
        {
            if (!value && ReferenceEquals(comp, RootNode.ComponentVM)) return;

            RunBatch(() =>
            {
                comp.SetCheckedSilently(value);

                if (value)
                {
                    foreach (var d in DescendantsOf(comp)) d.SetCheckedSilently(true);

                    var stack = new Stack<AGR_PackNGoComponentVM>(ParentsOf(comp));
                    while (stack.Count > 0)
                    {
                        var p = stack.Pop();
                        if (p.IsChecked) continue;
                        p.SetCheckedSilently(true);
                        foreach (var pp in ParentsOf(p)) stack.Push(pp);
                    }
                }
                else
                {
                    // Повторяем, пока что-то меняется: у потомка может быть несколько родителей
                    // внутри снимаемой ветки, и порядок обхода не важен.
                    var descendants = DescendantsOf(comp);
                    bool changed;
                    do
                    {
                        changed = false;
                        foreach (var d in descendants)
                        {
                            if (!d.IsChecked || ParentsOf(d).Any(p => p.IsChecked)) continue;
                            d.SetCheckedSilently(false);
                            changed = true;
                        }
                    } while (changed);
                }
            });
        }

        /// <summary>Все компоненты отмечены (для текста кнопки "Отметить все"/"Снять все").</summary>
        public bool IsAllChecked => AllComponents.All(c => c.IsChecked);

        public string ToggleAllText => IsAllChecked ? "Снять все" : "Отметить все";

        #endregion

        #region "Новизна" партномеров

        private void ComponentVM_StateChanged(object sender, EventArgs e)
        {
            if (_suspendRecalculate) return;
            RecalculateNewState();
        }

        private void RunBatch(Action action)
        {
            var wasSuspended = _suspendRecalculate;
            _suspendRecalculate = true;
            try
            {
                action();
            }
            finally
            {
                _suspendRecalculate = wasSuspended;
            }
            if (!wasSuspended) RecalculateNewState();
        }

        /// <summary>
        /// Пересчитывает IsNewPartNumber всех компонентов. Компонент "изменён", если он копируется
        /// и переименован, помечен "Новый" вручную или изменился кто-то из его отмеченных детей
        /// (состав сборки фактически другой). Партномер в копии пуст у изменённых и у тех, у кого
        /// его не было изначально. Не отмеченные не копируются - их партномер не трогаем.
        /// </summary>
        private void RecalculateNewState()
        {
            var changed = new Dictionary<AGR_PackNGoComponentVM, bool>();

            foreach (var comp in AllComponents)
            {
                var isNew = !comp.IsPurchased && (IsChanged(comp) || comp.HasNoOriginalPartNumber);
                comp.SetIsNewPartNumber(isNew);
            }

            OnPropertyChanged(nameof(IsAllChecked));
            OnPropertyChanged(nameof(ToggleAllText));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();

            bool IsChanged(AGR_PackNGoComponentVM comp)
            {
                if (changed.TryGetValue(comp, out var cached)) return cached;
                changed[comp] = false; // защита от циклов (в сборках SW их быть не должно)

                var result = comp.CanRename
                             && (comp.IsMarkedNew
                                 || comp.IsRenamed
                                 || ChildrenOf(comp).Any(IsChanged));
                changed[comp] = result;
                return result;
            }
        }

        #endregion

        #region Вариант представления

        private bool _isCardView;
        public bool IsCardView
        {
            get => _isCardView;
            set => Set(ref _isCardView, value);
        }

        #endregion

        #region Префикс / суффикс

        private bool _usePrefix;
        public bool UsePrefix
        {
            get => _usePrefix;
            set { if (Set(ref _usePrefix, value)) ApplyAffixes(); }
        }

        private string _prefix = string.Empty;
        public string Prefix
        {
            get => _prefix;
            set { if (Set(ref _prefix, value ?? string.Empty)) ApplyAffixes(); }
        }

        private bool _useSuffix;
        public bool UseSuffix
        {
            get => _useSuffix;
            set { if (Set(ref _useSuffix, value)) ApplyAffixes(); }
        }

        private string _suffix = string.Empty;
        public string Suffix
        {
            get => _suffix;
            set { if (Set(ref _suffix, value ?? string.Empty)) ApplyAffixes(); }
        }

        /// <summary>Передаёт префикс/суффикс всем компонентам; применяются они только к отмеченным
        /// и не покупным (см. AGR_PackNGoComponentVM.TargetName).</summary>
        private void ApplyAffixes()
        {
            var prefix = UsePrefix ? Prefix : string.Empty;
            var suffix = UseSuffix ? Suffix : string.Empty;
            RunBatch(() =>
            {
                foreach (var comp in AllComponents) comp.SetAffixes(prefix, suffix);
            });
        }

        #endregion

        #region SaveFolder ("Сохранить в папке")

        private string _saveFolder = string.Empty;
        public string SaveFolder
        {
            get => _saveFolder;
            set => Set(ref _saveFolder, value);
        }

        private void RootVM_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // Пока пользователь не выбрал папку вручную, держим значение по умолчанию
            // синхронизированным с итоговым именем главной сборки.
            if (e.PropertyName == nameof(AGR_PackNGoComponentVM.TargetName) && !_saveFolderManuallyEdited)
            {
                SaveFolder = BuildDefaultSaveFolder(RootNode.ComponentVM.TargetName);
            }
        }

        private static string BuildDefaultSaveFolder(string rootSaveAsName)
        {
            var baseFolder = AGR_Options.LocalWorkFolder ?? string.Empty;
            return Path.Combine(baseFolder, rootSaveAsName ?? string.Empty);
        }

        #endregion

        #region Найти/Заменить

        /// <summary>Применяет замену части строки в поле "Сохранить как" (без префикса/суффикса)
        /// к отмеченным, не покупным компонентам, чьё имя содержит искомую подстроку.</summary>
        private void ApplyFindReplace(string findWhat, string replaceWith)
        {
            RunBatch(() =>
            {
                foreach (var comp in AllComponents.Where(c => c.CanRename))
                {
                    if (comp.SaveAsName?.IndexOf(findWhat, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        comp.SaveAsName = ReplaceIgnoreCase(comp.SaveAsName, findWhat, replaceWith);
                    }
                }
            });
        }

        private static string ReplaceIgnoreCase(string source, string find, string replace)
        {
            if (string.IsNullOrEmpty(find)) return source;

            var sb = new System.Text.StringBuilder();
            int pos = 0;
            int idx;
            while ((idx = source.IndexOf(find, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                sb.Append(source, pos, idx - pos);
                sb.Append(replace);
                pos = idx + find.Length;
            }
            sb.Append(source, pos, source.Length - pos);
            return sb.ToString();
        }

        #endregion

        #region COMMANDS

        #region ShowTableCommand
        private ICommand _ShowTableCommand;
        public ICommand ShowTableCommand => _ShowTableCommand
            ??= new RelayCommand(OnShowTableCommandExecuted, CanShowTableCommandExecute);
        private bool CanShowTableCommandExecute(object p) => true;
        private void OnShowTableCommandExecuted(object p)
        {
            IsCardView = false;
        }
        #endregion

        #region ShowCardsCommand
        private ICommand _ShowCardsCommand;
        public ICommand ShowCardsCommand => _ShowCardsCommand
            ??= new RelayCommand(OnShowCardsCommandExecuted, CanShowCardsCommandExecute);
        private bool CanShowCardsCommandExecute(object p) => true;
        private void OnShowCardsCommandExecuted(object p)
        {
            IsCardView = true;
        }
        #endregion

        #region ToggleAllCommand
        private ICommand _ToggleAllCommand;
        public ICommand ToggleAllCommand => _ToggleAllCommand
            ??= new RelayCommand(OnToggleAllCommandExecuted, CanToggleAllCommandExecute);
        private bool CanToggleAllCommandExecute(object p) => !IsSaving;
        private void OnToggleAllCommandExecuted(object p)
        {
            var value = !IsAllChecked;
            var root = RootNode.ComponentVM;
            RunBatch(() =>
            {
                foreach (var comp in AllComponents)
                {
                    if (!value && ReferenceEquals(comp, root)) continue; // корень копируется всегда
                    comp.SetCheckedSilently(value);
                }
            });
        }
        #endregion

        #region BrowseFolderCommand
        private ICommand _BrowseFolderCommand;
        public ICommand BrowseFolderCommand => _BrowseFolderCommand
            ??= new RelayCommand(OnBrowseFolderCommandExecuted, CanBrowseFolderCommandExecute);
        private bool CanBrowseFolderCommandExecute(object p) => true;
        private void OnBrowseFolderCommandExecuted(object p)
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Выберите папку для сохранения",
                SelectedPath = Directory.Exists(SaveFolder) ? SaveFolder : (AGR_Options.LocalWorkFolder ?? string.Empty)
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                _saveFolderManuallyEdited = true;
                SaveFolder = dialog.SelectedPath;
            }
        }
        #endregion

        #region FindReplaceCommand
        private ICommand _FindReplaceCommand;
        public ICommand FindReplaceCommand => _FindReplaceCommand
            ??= new RelayCommand(OnFindReplaceCommandExecuted, CanFindReplaceCommandExecute);
        private bool CanFindReplaceCommandExecute(object p) => AllComponents.Any(c => c.CanRename);
        private void OnFindReplaceCommandExecuted(object p)
        {
            var frVm = new AGR_PackNGoFindReplaceVM();
            var frWindow = new AGR_PackNGoFindReplaceWindow
            {
                DataContext = frVm,
                Owner = p as Window,
                Topmost = true
            };

            var result = frWindow.ShowDialog();
            if (result == true && !string.IsNullOrEmpty(frVm.FindWhat))
            {
                ApplyFindReplace(frVm.FindWhat, frVm.ReplaceWith ?? string.Empty);
            }
        }
        #endregion

        #region SaveCommand

        private bool _isSaving;
        public bool IsSaving
        {
            get => _isSaving;
            private set => Set(ref _isSaving, value);
        }

        private ICommand _SaveCommand;
        public ICommand SaveCommand => _SaveCommand
            ??= new RelayCommand(OnSaveCommandExecuted, CanSaveCommandExecute);
        private bool CanSaveCommandExecute(object p) => !IsSaving;
        private void OnSaveCommandExecuted(object p)
        {
            if (IsSaving) return;

            if (string.IsNullOrWhiteSpace(SaveFolder))
            {
                MessageBox.Show("Укажите папку для сохранения.", "Pack'n'Go", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var checkedComponents = AllComponents.Where(c => c.IsChecked).ToList();
            if (checkedComponents.Count == 0)
            {
                MessageBox.Show("Не выбрано ни одного компонента для копирования.", "Pack'n'Go", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!ValidateTargetNames(checkedComponents)) return;

            IsSaving = true;
            IsLoading = true;
            try
            {
                Directory.CreateDirectory(SaveFolder);

                // 1. Копируем отмеченные файлы через нативный ISldWorks.CopyDocument - как и в
                // ComponentVersionService.CopyFilesToStorageAsync. Целевые пути задаём сами.
                LoadingStatus = "Копирование файлов...";
                var copyOk = ExecuteCopyDocument(checkedComponents);
                if (!copyOk)
                {
                    MessageBox.Show(
                        "Не удалось скопировать файлы. Подробности см. в логе.",
                        "Pack'n'Go", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                //Проверяем на readonly файлы, если есть - снимаем чтение
                LoadingStatus = "Проверка файлов 'только для чтения'...";
                CheckReadOnlyFiles();

                // 2. Партномера записываем не в исходник, а в СКОПИРОВАННЫЕ файлы. Для новых
                // значение просто сбрасывается в пустое - реальный номер и запись Component в БД
                // создаются позже командой "Присвоить новый партномер".
                LoadingStatus = "Простановка партномеров в скопированных файлах...";
                ApplyPartNumbersToCopy(checkedComponents);

                DialogResult = true;
                (p as Window)?.Close();
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Ошибка при выполнении Pack'n'Go.");
                MessageBox.Show($"Ошибка: {ex.Message}", "Pack'n'Go", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                IsSaving = false;
                IsLoading = false;
            }
        }
        #endregion

        #region CancelCommand
        private ICommand _CancelCommand;
        public ICommand CancelCommand => _CancelCommand
            ??= new RelayCommand(OnCancelCommandExecuted, CanCancelCommandExecute);
        private bool CanCancelCommandExecute(object p) => true;
        private void OnCancelCommandExecuted(object p)
        {
            DialogResult = false;
            (p as Window)?.Close();
        }
        #endregion

        #endregion

        #region Сохранение

        private string GetTargetPath(AGR_PackNGoComponentVM comp)
            => Path.Combine(SaveFolder, comp.TargetName + Path.GetExtension(comp.FilePath));

        /// <summary>Пустые имена, недопустимые символы и совпадение итоговых имён у разных файлов
        /// (одинаковое имя в одной папке - один файл перезапишет другой).</summary>
        private bool ValidateTargetNames(List<AGR_PackNGoComponentVM> checkedComponents)
        {
            var invalidChars = Path.GetInvalidFileNameChars();
            var bad = checkedComponents
                .Where(c => string.IsNullOrWhiteSpace(c.TargetName) || c.TargetName.IndexOfAny(invalidChars) >= 0)
                .Select(c => c.Name)
                .ToList();
            if (bad.Count > 0)
            {
                MessageBox.Show("Пустое имя или недопустимые символы в имени:\n" + string.Join("\n", bad),
                    "Pack'n'Go", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            var duplicates = checkedComponents
                .GroupBy(GetTargetPath, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => $"{Path.GetFileName(g.Key)}: {string.Join(", ", g.Select(c => c.Name))}")
                .ToList();
            if (duplicates.Count > 0)
            {
                MessageBox.Show("Разные компоненты получат одинаковое имя:\n" + string.Join("\n", duplicates),
                    "Pack'n'Go", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            return true;
        }

        /// <summary>
        /// Копирует файлы через нативный ISldWorks.CopyDocument - тот же метод, который
        /// используется в ComponentVersionService.CopyFilesToStorageAsync/CopyFilesToProdAsync.
        /// CopyDocument принимает явные пары "исходный путь -> целевой путь" для каждого файла.
        /// Файлы, которых нет в списке (не отмеченные), не копируются - ссылки на них в копиях
        /// сборок остаются на исходные файлы.
        /// </summary>
        private bool ExecuteCopyDocument(List<AGR_PackNGoComponentVM> checkedComponents)
        {
            try
            {
                // 1. Формируем параллельные массивы "исходный путь -> целевой путь" - модель
                // каждого отмеченного галочкой компонента, плюс его чертёж (.slddrw), если есть.
                var sourceList = new List<string>();
                var targetList = new List<string>();

                foreach (var comp in checkedComponents)
                {
                    if (string.IsNullOrEmpty(comp.FilePath)) continue;
                    if (comp.FilePath.Contains("Local\\Temp")) continue;

                    sourceList.Add(comp.FilePath);
                    targetList.Add(GetTargetPath(comp));

                    if (comp.HasDrawing)
                    {
                        var drawSource = Path.ChangeExtension(comp.FilePath, ".slddrw");
                        sourceList.Add(drawSource);
                        targetList.Add(Path.Combine(SaveFolder, comp.TargetName + Path.GetExtension(drawSource)));
                    }
                }

                if (sourceList.Count == 0)
                {
                    _logger?.LogWarning("Pack'n'Go: не найдено файлов для копирования.");
                    return false;
                }

                var sourceArray = sourceList.ToArray();
                var targetArray = targetList.ToArray();

                // 2. Корневой файл (сама сборка/деталь) передаётся в CopyDocument отдельными
                // параметрами (в дополнение к тому, что он же присутствует и в массивах).
                var rootComp = RootNode.ComponentVM;
                var rootIndex = Array.IndexOf(sourceArray, rootComp.FilePath);
                if (rootIndex < 0)
                {
                    _logger?.LogError("Pack'n'Go: корневой компонент не отмечен галочкой или недоступен - копирование невозможно.");
                    return false;
                }

                var sourceFile = sourceArray[rootIndex];
                var targetFile = targetArray[rootIndex];

                // 3. Закрываем все документы без сохранения перед копированием - как и в
                // CopyFilesToStorageAsync (true - подавляет запросы на сохранение).
                _logger?.LogDebug("Pack'n'Go: закрытие всех документов перед копированием.");
                _swApp.Sw.CloseAllDocuments(true);

                var errorsRaw = _swApp.Sw.CopyDocument(
                    sourceFile,
                    targetFile,
                    sourceArray,
                    targetArray,
                    (int)swMoveCopyOptions_e.swMoveCopyOptionsOverwriteExistingDocs
                );

                if (errorsRaw != 0)
                {
                    _logger?.LogError($"Pack'n'Go: ошибки SolidWorks при копировании через CopyDocument: {errorsRaw}");
                    return false;
                }

                _logger?.LogInformation($"Pack'n'Go: файлы успешно скопированы в {SaveFolder}.");
                return true;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Ошибка при копировании файлов через CopyDocument.");
                return false;
            }
        }

        /// <summary>
        /// Проставляет партномера в уже СКОПИРОВАННЫЕ файлы (а не в исходники): открывает
        /// скопированную корневую сборку/деталь, обходит её компоненты и для каждого скопированного
        /// (сопоставление по полному пути копии), у которого значение в копии отличается от
        /// решённого в диалоге, записывает свойство PartNumber и сохраняет документ.
        /// Не отмеченные компоненты в копии - это исходные файлы, их не трогаем.
        /// </summary>
        private void ApplyPartNumbersToCopy(List<AGR_PackNGoComponentVM> checkedComponents)
        {
            try
            {
                // Ключ - полный путь копии; значение - соответствующий ComponentVM из диалога.
                var lookup = new Dictionary<string, AGR_PackNGoComponentVM>(StringComparer.OrdinalIgnoreCase);
                foreach (var comp in checkedComponents.Where(c => !string.IsNullOrEmpty(c.FilePath)))
                {
                    lookup[Path.GetFullPath(GetTargetPath(comp))] = comp;
                }

                var rootComp = RootNode.ComponentVM;
                var rootCopyPath = GetTargetPath(rootComp);

                if (!File.Exists(rootCopyPath))
                {
                    _logger?.LogError($"Pack'n'Go: копия корневого файла не найдена: {rootCopyPath}");
                    return;
                }

                var viewModelCache = AGR_ServiceContainer.GetService<IAGR_ViewModelCacheService>();
                var componentFactory = AGR_ServiceContainer.GetService<IAGR_ComponentViewModelFactory>();
                if (viewModelCache == null || componentFactory == null)
                {
                    _logger?.LogError("Pack'n'Go: не удалось получить сервисы для простановки партномеров в копии.");
                    return;
                }

                // path -> нативный документ, в который реально что-то записали и который нужно сохранить.
                var docsToSave = new Dictionary<string, ModelDoc2>(StringComparer.OrdinalIgnoreCase);

                var rootDoc = _swApp.Documents.Open(rootCopyPath, DocumentState_e.Silent) as ISwDocument3D;
                if (rootDoc == null)
                {
                    _logger?.LogError($"Pack'n'Go: не удалось открыть копию {rootCopyPath}.");
                    return;
                }

                var rootCopyComponent = viewModelCache.GetOrCreate(rootDoc, d => componentFactory.CreateComponent(d));
                if (TryApplyPartNumber(rootCopyComponent, rootComp))
                {
                    AddDocToSave(docsToSave, rootDoc);
                }

                if (rootDoc is ISwAssembly rootAsmDoc)
                {
                    ApplyToChildrenRecursive(rootAsmDoc.Configurations.Active.Components, lookup, docsToSave);
                }

                // Сохраняем все документы, в которые реально что-то записали.
                foreach (var model in docsToSave.Values)
                {
                    try
                    {
                        model.ForceRebuild3(false);
                        int errors = 0, warnings = 0;
                        model.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
                        if (errors != 0)
                        {
                            _logger?.LogWarning($"Pack'n'Go: при сохранении {model.GetPathName()} код ошибки {errors}.");
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogWarning(ex, $"Pack'n'Go: не удалось сохранить {model.GetPathName()}.");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Ошибка при простановке партномеров в скопированных файлах.");
            }
        }

        private void ApplyToChildrenRecursive(IXComponentRepository repo,
            Dictionary<string, AGR_PackNGoComponentVM> lookup,
            Dictionary<string, ModelDoc2> docsToSave)
        {
            List<IXComponent> comps;
            try
            {
                comps = repo.ToList();
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Pack'n'Go: не удалось перечислить компоненты копии сборки.");
                return;
            }

            foreach (var xComp in comps)
            {
                try
                {
                    var state = xComp.State;
                    if (state.HasFlag(ComponentState_e.Suppressed)
                        || state.HasFlag(ComponentState_e.SuppressedIdMismatch))
                    {
                        continue;
                    }

                    var baseComp = xComp.AGR_BaseComponent();
                    if (baseComp == null) continue;

                    var filePath = (baseComp as IAGR_HasFile)?.CurrentModelFilePath
                                   ?? baseComp.SwDocument?.Path;
                    if (string.IsNullOrEmpty(filePath)) continue;

                    // Не скопированный компонент - это исходный файл: не пишем в него и не спускаемся
                    // внутрь (отмеченных детей у не отмеченной сборки не бывает, см. SetChecked).
                    if (!lookup.TryGetValue(Path.GetFullPath(filePath), out var dialogComponentVM)) continue;

                    if (TryApplyPartNumber(baseComp, dialogComponentVM)
                        && baseComp.SwDocument is ISwDocument3D swDoc3D)
                    {
                        AddDocToSave(docsToSave, swDoc3D);
                    }

                    if (baseComp.ComponentType == AGR_ComponentType_e.Assembly)
                    {
                        IXComponentRepository children = null;
                        try
                        {
                            children = xComp.Children;
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogDebug(ex, $"Pack'n'Go: у компонента {xComp.Name} в копии нет доступной структуры детей.");
                        }

                        if (children != null)
                        {
                            ApplyToChildrenRecursive(children, lookup, docsToSave);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, $"Pack'n'Go: ошибка простановки партномера для {xComp?.Name} в копии.");
                }
            }
        }

        /// <summary>Если записанный сейчас в копии партномер отличается от решённого в диалоге -
        /// записывает правильное значение в копию (через IAGR_BaseComponent.PartNumber, но уже на
        /// объекте, представляющем СКОПИРОВАННЫЙ документ). Возвращает true, если запись произошла
        /// (документ нужно будет сохранить).</summary>
        private bool TryApplyPartNumber(IAGR_BaseComponent copyComponent, AGR_PackNGoComponentVM dialogComponentVM)
        {
            if (dialogComponentVM.IsPurchased) return false;

            var targetPn = dialogComponentVM.PartNumber ?? string.Empty;
            var currentPn = copyComponent.PartNumber ?? string.Empty;

            if (string.Equals(currentPn, targetPn, StringComparison.Ordinal))
            {
                return false; // уже совпадает - в копии и так правильное значение (пришло из исходника)
            }

            copyComponent.PartNumber = targetPn;
            copyComponent.Article = null;
            return true;
        }

        private void CheckReadOnlyFiles()
        {
            var files = Directory.GetFiles(SaveFolder);
            foreach (var file in files)
            {
                if (File.GetAttributes(file)
                    .HasFlag(FileAttributes.ReadOnly))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }
            }
        }

        private static void AddDocToSave(Dictionary<string, ModelDoc2> docsToSave, ISwDocument3D swDoc)
        {
            var model = (swDoc as ISwDocument)?.Model as ModelDoc2;
            if (model == null) return;

            var path = swDoc.Path;
            if (string.IsNullOrEmpty(path)) return;

            docsToSave[path] = model;
        }

        #endregion
    }
}
