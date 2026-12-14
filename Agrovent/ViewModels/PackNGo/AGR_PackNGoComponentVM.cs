using System.IO;
using System.Windows.Input;
using Agrovent.Infrastructure.Commands;
using Agrovent.ViewModels.Base;
using AgroventInfrastructure.Enums;
using AgroventInfrastructure.Interfaces.Components;
using AgroventInfrastructure.Interfaces.Components.Base;

namespace Agrovent.ViewModels.PackNGo
{
    /// <summary>
    /// Общее ("разделяемое") состояние одного уникального файла компонента (детали или сборки)
    /// внутри диалога Pack'n'Go. Если один и тот же файл встречается в дереве сборки несколько раз
    /// (например, стандартная деталь сразу в двух подсборках), для него создаётся ровно один
    /// экземпляр этого класса - на него ссылаются все строки дерева (AGR_PackNGoNodeVM),
    /// представляющие эти вхождения. Благодаря этому редактирование значения в одной строке сразу
    /// отражается во всех остальных строках с тем же компонентом (см. AGR_PackNGoVM.GetOrCreateComponentVM).
    /// </summary>
    public class AGR_PackNGoComponentVM : BaseViewModel
    {
        /// <summary>
        /// Обёрнутый "боевой" компонент - тот же самый разделяемый экземпляр, который используется
        /// во всём приложении (кэш IAGR_ViewModelCacheService, см. AGR_ComponentExtension.AGR_BaseComponent()).
        /// ВАЖНО: в диалоге Pack'n'Go мы НИКОГДА не пишем в Component.PartNumber напрямую - это
        /// был бы открытый ИСХОДНЫЙ документ, а не копия. Партномер, который пользователь видит
        /// в таблице, вычисляется здесь (см. PartNumber ниже) и переносится в реальный файл уже
        /// после копирования - см. AGR_PackNGoVM.ApplyPartNumbersToCopy.
        /// </summary>
        public IAGR_BaseComponent Component { get; }

        public AGR_PackNGoComponentVM(IAGR_BaseComponent component)
        {
            Component = component ?? throw new ArgumentNullException(nameof(component));

            // Снимок состояния исходного документа на момент открытия диалога.
            _saveAsName = component.Name;
            _originalPartNumber = component.PartNumber ?? string.Empty;
            _isNewPartNumber = !IsPurchased && string.IsNullOrWhiteSpace(_originalPartNumber);
        }

        /// <summary>Пересчитать производные состояния (новизна, отметки) - выставляется владельцем
        /// диалога (AGR_PackNGoVM), поднимается при любом изменении, влияющем на них.</summary>
        public event EventHandler? StateChanged;

        #region Отображаемые (только для чтения) свойства компонента

        public string Name => Component.Name;
        public string Extension => Component.Extension;
        public AGR_ComponentType_e ComponentType => Component.ComponentType;

        /// <summary>Покупной компонент (AGR_ComponentType_e.Purchased) - используется "как есть",
        /// переименовывать его нельзя, а партномер в этом диалоге не отображается и не
        /// редактируется (см. SaveAsName/DisplayPartNumber/SetNewCommand ниже).</summary>
        public bool IsPurchased => ComponentType == AGR_ComponentType_e.Purchased;

        /// <summary>Путь к текущему файлу модели. Берём из IAGR_HasFile (кэшируется при создании
        /// VM компонента), а если компонент его не реализует - из живого SW-документа.</summary>
        public string FilePath => (Component as IAGR_HasFile)?.CurrentModelFilePath
                                   ?? Component.SwDocument?.Path
                                   ?? string.Empty;

        /// <summary>Превью модели из общего компонента; используется в таблице и карточках.</summary>
        public byte[]? Preview => Component.Preview;

        /// <summary>Папка исходного файла (колонка "В папке").</summary>
        public string SourceFolder => string.IsNullOrEmpty(FilePath) ? string.Empty : Path.GetDirectoryName(FilePath) ?? string.Empty;

        /// <summary>Есть ли у компонента чертёж (файл с тем же именем и расширением .slddrw).
        /// При сохранении он будет скопирован автоматически вместе с моделью и получит новое имя.</summary>
        public bool HasDrawing
        {
            get
            {
                if (string.IsNullOrEmpty(FilePath)) return false;
                var drawPath = Path.ChangeExtension(FilePath, ".slddrw");
                return !string.IsNullOrEmpty(drawPath) && File.Exists(drawPath);
            }
        }

        #endregion

        #region IsChecked ("копировать этот компонент")

        private bool _isChecked = true;

        /// <summary>Признак "включить в копирование". Общий для всех вхождений одного файла в дереве.
        /// Не отмеченный компонент не копируется: копии сборок продолжают ссылаться на исходный файл.
        /// Каскад по дереву выполняет AGR_PackNGoVM.SetChecked, здесь - только само значение.</summary>
        public bool IsChecked => _isChecked;

        internal void SetCheckedSilently(bool value)
        {
            if (_isChecked == value) return;
            _isChecked = value;
            OnPropertyChanged(nameof(IsChecked));
            OnPropertyChanged(nameof(CanRename));
            RaiseNameChanged();
        }

        #endregion

        #region SaveAsName / префикс / суффикс

        private string _saveAsName;

        /// <summary>Имя файла без расширения, без префикса и суффикса (редактируемая часть колонки
        /// "Сохранить как"). По умолчанию совпадает с текущим именем файла. Для покупных компонентов
        /// переименование игнорируется - они всегда используются "как есть".</summary>
        public string SaveAsName
        {
            get => _saveAsName;
            set
            {
                if (IsPurchased) return;

                value ??= string.Empty;
                if (_saveAsName == value) return;

                _saveAsName = value;
                OnPropertyChanged(nameof(SaveAsName));
                RaiseNameChanged();
            }
        }

        private string _prefix = string.Empty;
        private string _suffix = string.Empty;

        /// <summary>Префикс/суффикс из настроек окна. Владелец передаёт их всем компонентам,
        /// а применяются они только к тем, что будут переименованы (CanRename).</summary>
        internal void SetAffixes(string prefix, string suffix)
        {
            prefix ??= string.Empty;
            suffix ??= string.Empty;
            if (_prefix == prefix && _suffix == suffix) return;

            _prefix = prefix;
            _suffix = suffix;
            RaiseNameChanged();
        }

        /// <summary>Переименовывать можно только отмеченный и не покупной компонент.</summary>
        public bool CanRename => IsChecked && !IsPurchased;

        /// <summary>Префикс, который реально будет добавлен к имени (пусто, если не применяется).</summary>
        public string EffectivePrefix => CanRename ? _prefix : string.Empty;

        /// <summary>Суффикс, который реально будет добавлен к имени (пусто, если не применяется).</summary>
        public string EffectiveSuffix => CanRename ? _suffix : string.Empty;

        /// <summary>Итоговое имя файла копии без расширения. Для не отмеченных - исходное имя
        /// (файл не копируется, остаётся ссылка на исходник).</summary>
        public string TargetName => CanRename ? _prefix + _saveAsName + _suffix : Name;

        /// <summary>Итоговое имя отличается от исходного - имя подсвечивается зелёным,
        /// а партномер сбрасывается (см. AGR_PackNGoVM.RecalculateNewState).</summary>
        public bool IsRenamed => CanRename && !string.Equals(TargetName, Name, StringComparison.OrdinalIgnoreCase);

        private void RaiseNameChanged()
        {
            OnPropertyChanged(nameof(EffectivePrefix));
            OnPropertyChanged(nameof(EffectiveSuffix));
            OnPropertyChanged(nameof(TargetName));
            OnPropertyChanged(nameof(IsRenamed));
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        #endregion

        #region PartNumber / IsNewPartNumber

        private readonly string _originalPartNumber;

        /// <summary>Партномер, который диалог запишет в КОПИЮ файла: исходный, либо пустой для
        /// "новых" компонентов. Pack'n'Go сам новый партномер не генерирует и запись Component
        /// в БД не создаёт - это делает отдельная команда "Присвоить новый партномер".</summary>
        public string PartNumber => IsNewPartNumber ? string.Empty : _originalPartNumber;

        /// <summary>Значение для отображения в колонке PartNumber. Для покупных компонентов
        /// партномер в этом диалоге не показывается вообще.</summary>
        public string DisplayPartNumber => IsPurchased ? string.Empty : PartNumber;

        private bool _isNewPartNumber;

        /// <summary>Партномер пуст - ячейка подсвечивается светло-зелёным. Вычисляется владельцем
        /// диалога (AGR_PackNGoVM.RecalculateNewState): переименован, помечен "Новый" вручную,
        /// изменился кто-то из детей, либо партномера не было изначально.</summary>
        public bool IsNewPartNumber => _isNewPartNumber;

        internal void SetIsNewPartNumber(bool value)
        {
            if (_isNewPartNumber == value) return;
            _isNewPartNumber = value;
            OnPropertyChanged(nameof(IsNewPartNumber));
            OnPropertyChanged(nameof(PartNumber));
            OnPropertyChanged(nameof(DisplayPartNumber));
        }

        /// <summary>Партномера не было у исходного файла.</summary>
        public bool HasNoOriginalPartNumber => string.IsNullOrWhiteSpace(_originalPartNumber);

        private bool _isMarkedNew;

        /// <summary>Пользователь явно выбрал "Новый" в контекстном меню ячейки PartNumber.</summary>
        public bool IsMarkedNew
        {
            get => _isMarkedNew;
            set
            {
                if (Set(ref _isMarkedNew, value))
                {
                    StateChanged?.Invoke(this, EventArgs.Empty);
                }
            }
        }

        #endregion

        #region COMMANDS

        #region SetNewCommand
        private ICommand _SetNewCommand;
        public ICommand SetNewCommand => _SetNewCommand
            ??= new RelayCommand(OnSetNewCommandExecuted, CanSetNewCommandExecute);
        private bool CanSetNewCommandExecute(object p) => CanRename && !IsMarkedNew;
        private void OnSetNewCommandExecuted(object p)
        {
            IsMarkedNew = true;
        }
        #endregion

        #region ResetNewCommand
        private ICommand _ResetNewCommand;
        public ICommand ResetNewCommand => _ResetNewCommand
            ??= new RelayCommand(OnResetNewCommandExecuted, CanResetNewCommandExecute);
        private bool CanResetNewCommandExecute(object p) => IsMarkedNew;
        private void OnResetNewCommandExecuted(object p)
        {
            IsMarkedNew = false;
        }
        #endregion

        #endregion
    }
}
