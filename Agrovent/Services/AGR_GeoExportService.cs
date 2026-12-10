using System.Collections;
using System.IO;
using Agrovent.Geo;
using Agrovent.ViewModels.Windows;
using Agrovent.Views.Windows;
using Microsoft.Extensions.Logging;
using SolidWorks.Interop.sldworks;
using Xarial.XCad.Base.Enums;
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
            var application = _swApp.Sw as ISldWorks;
            if (application == null)
                throw new InvalidOperationException("COM-интерфейс SolidWorks недоступен");
            var destination = _settings.GetActiveDestination();
            if (string.IsNullOrWhiteSpace(destination.Path))
                throw new InvalidOperationException("В настройках GEO/DXF не задана папка");

            var models = new List<ModelDoc2>();
            if (document is ISwPart)
            {
                if (document.Model is ModelDoc2 model)
                    models.Add(model);
            }
            else if (document is ISwAssembly && document.Model is AssemblyDoc assembly)
            {
                var components = assembly.GetComponents(false) as IEnumerable;
                foreach (var component in components?.Cast<object>().OfType<Component2>()
                         ?? Enumerable.Empty<Component2>())
                {
                    if (component.IsSuppressed())
                        continue;
                    if (component.GetModelDoc2() is ModelDoc2 model)
                        models.Add(model);
                }
            }

            var unique = models
                .GroupBy(m => string.IsNullOrWhiteSpace(m.GetPathName()) ? m.GetTitle() : m.GetPathName(),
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
                try
                {
                    var result = SolidWorksGeoExporter.ExportOpenDocument(application, model, destination.Path);
                    created++;
                    _logger.LogInformation("GEO/DXF созданы: {Geo}; {Dxf}", result.GeoPath, result.DxfPath);
                }
                catch (Exception ex)
                {
                    var name = Path.GetFileNameWithoutExtension(model.GetPathName());
                    if (string.IsNullOrWhiteSpace(name)) name = model.GetTitle();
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
        #endregion
    }
}
