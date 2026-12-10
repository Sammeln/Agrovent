using System.Globalization;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace Agrovent.Geo
{
    public sealed class GeoExportResult
    {
        public string GeoPath { get; init; } = string.Empty;
        public string DxfPath { get; init; } = string.Empty;
        public double Thickness { get; init; }
        public int ContourCount { get; init; }
        public double Width { get; init; }
        public double Height { get; init; }
    }

    /// <summary>
    /// Единый маршрут для add-in и BatchHelper. Штатная листовая деталь выгружается
    /// через IPartDoc.ExportToDWG2; для остальных используется конфигурация «Развертка».
    /// В GEO/DXF остаются только внешний и внутренние контуры реза.
    /// </summary>
    public static class SolidWorksGeoExporter
    {
        private const string FlatConfigurationName = "Развертка";
        private const int ExportGeometry = 1; // CHECK: в interop SW2017 нет именованного enum, значение ExportGeometry = 1.

        #region METHODS
        public static GeoExportResult ExportFile(ISldWorks application, string modelPath,
            string targetDirectory, string? partNumber = null, string? displayName = null)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
                throw new FileNotFoundException("Файл детали не найден", modelPath);

            var errors = 0;
            var warnings = 0;
            var model = application.OpenDoc6(modelPath, (int)swDocumentTypes_e.swDocPART,
                (int)swOpenDocOptions_e.swOpenDocOptions_Silent, string.Empty, ref errors, ref warnings)
                ?? throw new InvalidOperationException($"SolidWorks не открыл деталь (ошибка {errors}): {modelPath}");
            try
            {
                // ExportToDWG2 надёжно работает для активного документа, как при ручном экспорте.
                // В BatchHelper это особенно важно: OpenDoc6 сам по себе не гарантирует активацию.
                var activationErrors = 0;
                model = application.ActivateDoc2(model.GetTitle(), false, ref activationErrors) as ModelDoc2
                    ?? throw new InvalidOperationException(
                        $"SolidWorks не активировал деталь (ошибка {activationErrors}): {modelPath}");
                return ExportOpenDocument(application, model, targetDirectory, partNumber, displayName);
            }
            finally
            {
                // BatchHelper открывает отдельный документ и обязан закрыть только его.
                application.CloseDoc(model.GetTitle());
            }
        }

        public static GeoExportResult ExportOpenDocument(ISldWorks application, ModelDoc2 model,
            string targetDirectory, string? partNumber = null, string? displayName = null)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (model is not PartDoc part)
                throw new NotSupportedException("GEO/DXF можно создать только для детали");
            if (string.IsNullOrWhiteSpace(targetDirectory))
                throw new InvalidOperationException("Не задана папка для GEO/DXF");

            var modelPath = model.GetPathName();
            if (string.IsNullOrWhiteSpace(modelPath))
                throw new InvalidOperationException("Сначала сохраните деталь на диск: SolidWorks не экспортирует несохранённую модель");

            var activeConfiguration = (model.GetActiveConfiguration() as Configuration)?.Name ?? string.Empty;
            partNumber = FirstNotEmpty(partNumber,
                ReadProperty(model, "Обозначение", string.Empty),
                ReadProperty(model, "Обозначение", activeConfiguration));
            displayName = FirstNotEmpty(displayName,
                ReadProperty(model, "Наименование", string.Empty),
                ReadProperty(model, "Наименование", activeConfiguration));
            var fileBaseName = BuildFileBaseName(modelPath, partNumber, displayName);
            var configurationNames = ((object[])model.GetConfigurationNames()).Cast<string>().ToArray();
            var hasFlatConfiguration = configurationNames.Contains(FlatConfigurationName, StringComparer.OrdinalIgnoreCase);
            var nativeThickness = GetNativeThickness(model);

            var tempDirectory = Path.Combine(Path.GetTempPath(), "Agrovent.Geo", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
            var tempDxf = Path.Combine(tempDirectory, "flat.dxf");
            try
            {
                double thickness;
                var exported = false;
                if (nativeThickness > 0)
                {
                    thickness = nativeThickness;
                    exported = part.ExportToDWG2(tempDxf, modelPath,
                        (int)swExportToDWG_e.swExportToDWG_ExportSheetMetal, true, null,
                        false, false, ExportGeometry, null) && File.Exists(tempDxf);
                }
                else
                {
                    thickness = 0;
                }

                if (!exported)
                {
                    if (!hasFlatConfiguration)
                        throw new NotSupportedException(
                            "Деталь не имеет рабочей штатной развёртки и конфигурации «Развертка»");
                    thickness = ReadThicknessProperty(model, FlatConfigurationName);
                    if (!(thickness > 0) && nativeThickness > 0)
                        thickness = nativeThickness;
                    ExportFlatConfiguration(application, model, modelPath, FlatConfigurationName, tempDxf);
                }
                if (!(thickness > 0))
                    throw new InvalidDataException(
                        "Не удалось определить толщину листа. Проверьте SheetMetal или свойство «Заготовка - толщина(мм)»");

                var conversion = DxfToGeoConverter.ConvertFile(tempDxf, fileBaseName, thickness);
                Directory.CreateDirectory(targetDirectory);
                var geoPath = Path.Combine(targetDirectory, fileBaseName + ".geo");
                var dxfPath = Path.Combine(targetDirectory, fileBaseName + ".dxf");
                WriteAtomically(geoPath, conversion.GeoBytes);
                WriteAtomically(dxfPath, Encoding.Latin1.GetBytes(conversion.CleanDxfText));

                return new GeoExportResult
                {
                    GeoPath = geoPath,
                    DxfPath = dxfPath,
                    Thickness = thickness,
                    ContourCount = conversion.OuterContourCount + conversion.InnerContourCount,
                    Width = conversion.Width,
                    Height = conversion.Height
                };
            }
            finally
            {
                try { Directory.Delete(tempDirectory, true); } catch { /* временные файлы не влияют на результат */ }
            }
        }

        private static void ExportFlatConfiguration(ISldWorks application, ModelDoc2 model,
            string modelPath, string configurationName, string dxfPath)
        {
            var originalConfiguration = (model.GetActiveConfiguration() as Configuration)?.Name;
            ModelDoc2? drawing = null;
            try
            {
                if (!model.ShowConfiguration2(configurationName))
                    throw new InvalidOperationException($"Не удалось включить конфигурацию «{configurationName}»");
                var template = application.GetUserPreferenceStringValue(
                    (int)swUserPreferenceStringValue_e.swDefaultTemplateDrawing);
                if (string.IsNullOrWhiteSpace(template))
                    throw new InvalidOperationException("В SolidWorks не задан шаблон чертежа по умолчанию");

                drawing = application.NewDocument(template, 0, 0, 0) as ModelDoc2
                    ?? throw new InvalidOperationException("SolidWorks не создал временный чертёж");
                var drawingDoc = (DrawingDoc)drawing;
                // Для ручной плоской конфигурации используется вид спереди; масштаб строго 1:1.
                // CHECK: ориентацию нестандартных ручных конфигураций нужно проверить на реальных деталях.
                var view = drawingDoc.CreateDrawViewFromModelView3(modelPath, "*Front", 0.15, 0.15, 0)
                    ?? throw new InvalidOperationException("Не удалось создать вид плоской конфигурации на чертеже");
                view.UseSheetScale = 0;
                view.ScaleDecimal = 1.0;
                view.ReferencedConfiguration = configurationName;
                view.ShowSheetMetalBendNotes = false;

                var errors = 0;
                var warnings = 0;
                if (!drawing.Extension.SaveAs(dxfPath, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref errors, ref warnings)
                    || !File.Exists(dxfPath))
                    throw new InvalidOperationException($"SolidWorks не сохранил DXF плоской конфигурации (ошибка {errors})");
            }
            finally
            {
                if (drawing != null)
                    application.CloseDoc(drawing.GetTitle());
                if (!string.IsNullOrEmpty(originalConfiguration)
                    && !string.Equals(originalConfiguration, configurationName, StringComparison.OrdinalIgnoreCase))
                    model.ShowConfiguration2(originalConfiguration);
            }
        }

        private static double GetNativeThickness(ModelDoc2 model)
        {
            for (var feature = model.FirstFeature() as Feature;
                 feature != null;
                 feature = feature.GetNextFeature() as Feature)
            {
                try
                {
                    if (feature.GetDefinition() is SheetMetalFeatureData sheetMetal)
                    {
                        var thickness = sheetMetal.Thickness * 1000.0;
                        if (thickness > 0)
                            return thickness;
                    }
                }
                catch (InvalidCastException) { }
                catch (System.Runtime.InteropServices.COMException) { }
            }
            return 0;
        }

        private static double ReadThicknessProperty(ModelDoc2 model, string configuration)
        {
            foreach (var property in new[] { "Заготовка - толщина(мм)", "Толщина листового металла" })
            {
                var value = FirstNotEmpty(ReadProperty(model, property, configuration),
                    ReadProperty(model, property, string.Empty));
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.GetCultureInfo("ru-RU"), out var result)
                    || double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
                    return result;
            }
            return 0;
        }

        private static string? ReadProperty(ModelDoc2 model, string property, string configuration)
        {
            try
            {
                var manager = model.Extension.CustomPropertyManager[configuration];
                manager.Get5(property, false, out _, out var resolved, out _);
                return string.IsNullOrWhiteSpace(resolved) ? null : resolved;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return null;
            }
        }

        private static string BuildFileBaseName(string modelPath, string? partNumber, string? displayName)
        {
            var modelName = Path.GetFileNameWithoutExtension(modelPath);
            var result = string.IsNullOrWhiteSpace(partNumber)
                ? modelName
                : $"{partNumber}.{FirstNotEmpty(displayName, modelName)}";
            foreach (var invalid in Path.GetInvalidFileNameChars())
                result = result.Replace(invalid, '_');
            return result.Trim();
        }

        private static string? FirstNotEmpty(params string?[] values)
            => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        private static void WriteAtomically(string path, byte[] bytes)
        {
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            var temp = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, path, true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        #endregion
    }
}
