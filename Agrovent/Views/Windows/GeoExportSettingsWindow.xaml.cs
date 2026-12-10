using System.Windows;
using Agrovent.ViewModels.Windows;

namespace Agrovent.Views.Windows
{
    public partial class GeoExportSettingsWindow : Window
    {
        public GeoExportSettingsWindow(AGR_GeoExportSettingsVM viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            viewModel.CloseRequested += (_, accepted) => DialogResult = accepted;
        }
    }
}
