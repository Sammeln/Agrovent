using System;
using System.Collections.ObjectModel;
using Agrovent.ViewModels.Base;

namespace Agrovent.ViewModels.PackNGo
{
    /// <summary>
    /// Один узел дерева сборки в диалоге Pack'n'Go - конкретная позиция конкретного компонента
    /// в структуре сборки (уровень вложенности, родитель, дочерние узлы). Если один и тот же файл
    /// используется в сборке несколько раз, для него будет создано несколько узлов - но все они
    /// будут ссылаться на один и тот же экземпляр AGR_PackNGoComponentVM (см. ComponentVM),
    /// поэтому редактирование в одной строке сразу видно в остальных.
    /// </summary>
    public class AGR_PackNGoNodeVM : BaseViewModel
    {
        public AGR_PackNGoComponentVM ComponentVM { get; }
        public AGR_PackNGoNodeVM? Parent { get; }
        public int Level { get; }

        internal AGR_PackNGoVM? Owner { get; set; }

        public ObservableCollection<AGR_PackNGoNodeVM> Children { get; } = new ObservableCollection<AGR_PackNGoNodeVM>();

        /// <summary>Общие для окна ширины колонок (строки привязываются к ним, см. AGR_TreeColumnWidthConverter).</summary>
        public AGR_PackNGoColumnsVM? Columns => Owner?.Columns;

        private int _quantity = 1;

        /// <summary>Количество экземпляров этого файла в составе НЕПОСРЕДСТВЕННОГО родителя
        /// (см. AGR_PackNGoVM.BuildChildrenFromRepo - такие экземпляры схлопываются в одну строку).</summary>
        public int Quantity
        {
            get => _quantity;
            set
            {
                if (Set(ref _quantity, value))
                {
                    OnPropertyChanged(nameof(DisplayName));
                }
            }
        }

        /// <summary>Имя компонента для колонки "Имя" - с количеством, если сгруппировано
        /// несколько одинаковых экземпляров, напр. "Болт М6х20 (×3)".</summary>
        public string DisplayName => Quantity > 1
            ? $"{ComponentVM.Name} (×{Quantity})"
            : ComponentVM.Name;

        /// <summary>Корень копируется всегда - его галочку снять нельзя.</summary>
        public bool CanToggle => Parent != null;

        /// <summary>Отметка из UI: каскад по дереву выполняет AGR_PackNGoVM.SetChecked.</summary>
        public bool IsChecked
        {
            get => ComponentVM.IsChecked;
            set
            {
                if (ComponentVM.IsChecked == value || !CanToggle) return;
                Owner?.SetChecked(ComponentVM, value);
            }
        }

        private bool _isExpanded = true;
        public bool IsExpanded
        {
            get => _isExpanded;
            set => Set(ref _isExpanded, value);
        }

        public AGR_PackNGoNodeVM(AGR_PackNGoComponentVM componentVM, AGR_PackNGoNodeVM? parent, int level, int quantity = 1)
        {
            ComponentVM = componentVM ?? throw new ArgumentNullException(nameof(componentVM));
            Parent = parent;
            Level = level;
            _quantity = quantity;

            ComponentVM.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AGR_PackNGoComponentVM.IsChecked))
                {
                    OnPropertyChanged(nameof(IsChecked));
                }
            };
        }
    }
}
