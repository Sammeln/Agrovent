using Agrovent.ViewModels.Base;

namespace Agrovent.ViewModels.PackNGo
{
    /// <summary>
    /// Ширины колонок дерева Pack'n'Go (px). Один экземпляр на окно: к нему привязаны и заголовок
    /// (меняется перетаскиванием границы), и все строки дерева - поэтому колонки двигаются вместе.
    /// </summary>
    public class AGR_PackNGoColumnsVM : BaseViewModel
    {
        public const double MinWidth = 40;

        private double _previewWidth = 64;
        public double PreviewWidth
        {
            get => _previewWidth;
            set => Set(ref _previewWidth, Math.Max(MinWidth, value));
        }

        private double _nameWidth = 300;
        public double NameWidth
        {
            get => _nameWidth;
            set => Set(ref _nameWidth, Math.Max(MinWidth, value));
        }

        private double _folderWidth = 220;
        public double FolderWidth
        {
            get => _folderWidth;
            set => Set(ref _folderWidth, Math.Max(MinWidth, value));
        }

        private double _saveAsWidth = 320;
        public double SaveAsWidth
        {
            get => _saveAsWidth;
            set => Set(ref _saveAsWidth, Math.Max(MinWidth, value));
        }

        private double _partNumberWidth = 160;
        public double PartNumberWidth
        {
            get => _partNumberWidth;
            set => Set(ref _partNumberWidth, Math.Max(MinWidth, value));
        }
    }
}
