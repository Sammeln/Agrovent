using System.Windows;
using System.Windows.Controls.Primitives;
using Agrovent.ViewModels.PackNGo;

namespace Agrovent.Views.Windows
{
    /// <summary>
    /// Окно "Pack'n'Go". Вся логика в AGR_PackNGoVM, окно - чистое представление.
    /// После закрытия результат доступен через AGR_PackNGoVM.DialogResult (Save/Cancel
    /// сами закрывают окно и выставляют это значение, поэтому DialogResult самого окна
    /// не используется напрямую).
    /// </summary>
    public partial class AGR_PackNGoWindow : Window
    {
        public AGR_PackNGoWindow()
        {
            InitializeComponent();
        }

        public AGR_PackNGoVM ViewModel => DataContext as AGR_PackNGoVM;

        /// <summary>Перетаскивание границы колонки в заголовке: меняется ширина только этой колонки
        /// (как в DataGrid). Tag Thumb'а - имя колонки.</summary>
        private void ColumnThumb_DragDelta(object sender, DragDeltaEventArgs e)
        {
            var columns = ViewModel?.Columns;
            if (columns == null || sender is not Thumb thumb) return;

            switch (thumb.Tag as string)
            {
                case "Preview": columns.PreviewWidth += e.HorizontalChange; break;
                case "Name": columns.NameWidth += e.HorizontalChange; break;
                case "Folder": columns.FolderWidth += e.HorizontalChange; break;
                case "SaveAs": columns.SaveAsWidth += e.HorizontalChange; break;
                case "PartNumber": columns.PartNumberWidth += e.HorizontalChange; break;
            }
        }
    }
}
