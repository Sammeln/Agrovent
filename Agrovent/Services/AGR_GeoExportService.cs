using System.IO;
using Agrovent.Geo;
using Agrovent.ViewModels.Windows;
using Agrovent.Views.Windows;
using Microsoft.Extensions.Logging;
using Xarial.XCad.Base.Enums;
using Xarial.XCad.Documents;
using Xarial.XCad.Documents.Enums;
using Xarial.XCad.SolidWorks;
using Xarial.XCad.SolidWorks.Documents;

namespace Agrovent.Services
{
    /// <summary>Автономная генерация GEO/DXF из add-in: без DataContext, Jobs и ArtifactPlacements.</summary>
    public sealed class AGR_GeoExportService
    {
        private readonly ISwApplication _swApp;
        private readonly AGR_GeoSettingsService _settings;
        private readonly ILogger<AGR_GeoExportService> _logger;

        #region CTOR
        public AGR_GeoExportService(ISwApplication swApp, AGR_GeoSettingsService settings,
            ILogger<AGR_GeoExportService> logger)
        {
            _swApp = swApp;
            _settings = settings;
            _logger = logger;
        }
        #endregion

        #region METHODS
        public bool OpenSettings()
        {
            var viewModel = new AGR_GeoExportSettingsVM(_settings);
            var window = new GeoExportSettingsWindow(viewModel);
            return window.ShowDialog() == true;
        }

        public Task<bool> GenerateAsync()
        {
            var active = _swApp.Documents.Active;
            if (active is not ISwDocument3D document)
            {
                _swApp.ShowMessageBox("Откройте деталь или сборку.", MessageBoxIcon_e.Warning);
                return Task.FromResult(false);
            }
            var destination = _settings.GetActiveDestination();
            if (string.IsNullOrWhiteSpace(destination.Path))
                throw new InvalidOperationException("В настройках GEO/DXF не задана папка");

            var models = new List<ISwPart>();
            if (document is ISwPart part)
            {
                models.Add(part);
            }
            else if (document is ISwAssembly assembly)
            {
                models.AddRange(EnumerateParts(assembly.Configurations.Active.Components));
            }

            var unique = models
                .GroupBy(m => string.IsNullOrWhiteSpace(m.Path) ? m.Title : m.Path,
                    StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            if (unique.Count == 0)
            {
                _swApp.ShowMessageBox("Не найдено доступных деталей. Погашенные и незагруженные компоненты пропущены.",
                    MessageBoxIcon_e.Warning);
                return Task.FromResult(false);
            }

            var created = 0;
            var errors = new List<string>();
            foreach (var model in unique)
            {
                // После закрытия компонента его Path/Title могут быть недоступны, поэтому
                // имя для журнала и сообщения об ошибке сохраняем заранее.
                var name = Path.GetFileNameWithoutExtension(model.Path);
                if (string.IsNullOrWhiteSpace(name)) name = model.Title;
                try
                {
                    var result = document is ISwAssembly
                        ? SolidWorksGeoExporter.ExportAssemblyComponent(_swApp, model, destination.Path)
                        : SolidWorksGeoExporter.ExportOpenDocument(_swApp, model, destination.Path);
                    created++;
                    _logger.LogInformation("GEO/DXF созданы: {Geo}; {Dxf}", result.GeoPath, result.DxfPath);
                }
                catch (Exception ex)
                {
                    errors.Add(name + ": " + ex.Message);
                    _logger.LogError(ex, "Не удалось создать GEO/DXF для {Model}", name);
                }
            }

            var message = $"Папка: {destination.Name} — {destination.Path}\n" +
                          $"Создано деталей: {created}; ошибок/пропусков: {errors.Count}.";
            if (errors.Count > 0)
                message += "\n\n" + string.Join("\n", errors.Take(12)) +
                           (errors.Count > 12 ? $"\n… и ещё {errors.Count - 12}" : string.Empty);
            _swApp.ShowMessageBox(message, errors.Count == 0 ? MessageBoxIcon_e.Info : MessageBoxIcon_e.Warning);
            return Task.FromResult(created > 0 && errors.Count == 0);
        }

        private static IEnumerable<ISwPart> EnumerateParts(IEnumerable<IXComponent> components)
        {
            foreach (var component in components)
            {
                var unavailable = ComponentState_e.Suppressed | ComponentState_e.SuppressedIdMismatch;
                if ((component.State & unavailable) != 0)
                    continue;

                if (component.ReferencedDocument is ISwPart part)
                    yield return part;

                foreach (var childPart in EnumerateParts(component.Children))
                    yield return childPart;
            }
        }
        #endregion
    }
}
