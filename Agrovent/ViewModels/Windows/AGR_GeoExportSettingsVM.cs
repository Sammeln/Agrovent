using System.Collections.ObjectModel;
using System.Windows.Input;
using Agrovent.Infrastructure.Commands;
using Agrovent.Services;
using Agrovent.ViewModels.Base;

namespace Agrovent.ViewModels.Windows
{
    public sealed class AGR_GeoDestinationVM : BaseViewModel
    {
        private string _name;
        private string _path;
        private bool _isSelected;
        private readonly Action<AGR_GeoDestinationVM> _select;

        #region CTOR
        public AGR_GeoDestinationVM(GeoExportDestination model, bool isSelected,
            Action<AGR_GeoDestinationVM> select)
        {
            Id = model.Id;
            _name = model.Name;
            _path = model.Path;
            _isSelected = isSelected;
            _select = select;
        }
        #endregion

        #region PROPS
        public string Id { get; }
        public string Name { get => _name; set => Set(ref _name, value); }
        public string Path { get => _path; set => Set(ref _path, value); }
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (Set(ref _isSelected, value) && value)
                    _select(this);
            }
        }
        #endregion
    }

    public sealed class AGR_GeoExportSettingsVM : BaseViewModel
    {
        private readonly AGR_GeoSettingsService _settingsService;

        #region CTOR
        public AGR_GeoExportSettingsVM(AGR_GeoSettingsService settingsService)
        {
            _settingsService = settingsService;
            var settings = settingsService.Load();
            Destinations = new ObservableCollection<AGR_GeoDestinationVM>(
                settings.Destinations.Select(d => new AGR_GeoDestinationVM(d,
                    d.Id == settings.ActiveDestinationId, SelectDestination)));
        }
        #endregion

        #region PROPS
        public ObservableCollection<AGR_GeoDestinationVM> Destinations { get; }
        public event EventHandler<bool>? CloseRequested;
        #endregion

        #region COMMANDS
        #region OkCommand
        private ICommand? _okCommand;
        public ICommand OkCommand => _okCommand ??= new RelayCommand(OnOkCommandExecuted, CanOkCommandExecute);
        private bool CanOkCommandExecute(object p) => Destinations.Count(d => d.IsSelected) == 1;
        private void OnOkCommandExecuted(object p)
        {
            var settings = new GeoExportSettings
            {
                ActiveDestinationId = Destinations.Single(d => d.IsSelected).Id,
                Destinations = Destinations.Select(d => new GeoExportDestination
                {
                    Id = d.Id,
                    Name = d.Name.Trim(),
                    Path = d.Path.Trim()
                }).ToList()
            };
            _settingsService.Save(settings);
            CloseRequested?.Invoke(this, true);
        }
        #endregion

        #region CancelCommand
        private ICommand? _cancelCommand;
        public ICommand CancelCommand => _cancelCommand ??= new RelayCommand(OnCancelCommandExecuted);
        private void OnCancelCommandExecuted(object p) => CloseRequested?.Invoke(this, false);
        #endregion
        #endregion

        #region METHODS
        private void SelectDestination(AGR_GeoDestinationVM selected)
        {
            foreach (var destination in Destinations.Where(d => d != selected && d.IsSelected))
                destination.IsSelected = false;
        }
        #endregion
    }
}
