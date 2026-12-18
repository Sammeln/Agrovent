using System.Windows;
using System.Windows.Controls.Primitives;
using Agrovent.ViewModels.Windows;

namespace Agrovent.Views.Windows
{
    /// <summary>
    /// Окно выбора компонентов для «Взять на редактирование» / «Отменить редактирование».
    /// Вся логика в AGR_EditSelectionViewModel; результат в AGR_EditSelectionViewModel.DialogResult.
    /// </summary>
    public partial class AGR_EditSelectionWindow : Window
    {
        public AGR_EditSelectionWindow()
        {
            InitializeComponent();
        }

        public AGR_EditSelectionViewModel ViewModel => DataContext as AGR_EditSelectionViewModel;

        /// <summary>Перетаскивание границы колонки меняет общую ширину заголовка и всех строк.</summary>
        private void ColumnThumb_DragDelta(object sender, DragDeltaEventArgs e)
        {
            var columns = ViewModel?.Columns;
            if (columns == null || sender is not Thumb thumb) return;

            switch (thumb.Tag as string)
            {
                case "Preview": columns.PreviewWidth += e.HorizontalChange; break;
                case "PartNumber": columns.PartNumberWidth += e.HorizontalChange; break;
                case "Name": columns.NameWidth += e.HorizontalChange; break;
                case "Version": columns.VersionWidth += e.HorizontalChange; break;
                case "State": columns.StateWidth += e.HorizontalChange; break;
            }
        }
    }
}
