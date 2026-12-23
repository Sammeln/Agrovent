using System.Globalization;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using Xarial.XCad.Documents;
using Xarial.XCad.Documents.Enums;
using Xarial.XCad.Documents.Extensions;
using Xarial.XCad.Documents.Structures;
using Xarial.XCad.SolidWorks;
using Xarial.XCad.SolidWorks.Documents;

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
    /// Единый маршрут для add-in и BatchHelper. Перед штатным IPartDoc.ExportToDWG2
    /// подготавливаются конфигурация с «разв» в имени и параметры FlatPattern.
    /// Если штатный экспорт недоступен, используется временный чертёж плоской конфигурации.
    /// В GEO/DXF остаются только внешний и внутренние контуры реза.
    /// </summary>
    public static class SolidWorksGeoExporter
    {
        private const string FlatConfigurationMarker = "разв";
        private const int ExportGeometry = 1; // CHECK: в interop SW2017 нет именованного enum, значение ExportGeometry = 1.

        #region METHODS
        public static GeoExportResult ExportFile(ISwApplication application, string modelPath,
            string targetDirectory, string? partNumber = null, string? displayName = null)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
                throw new FileNotFoundException("Файл детали не найден", modelPath);

            var document = application.Documents.Open(modelPath, DocumentState_e.Silent);
            try
            {
                if (document is not ISwPart part)
                    throw new NotSupportedException("GEO/DXF можно создать только для детали");
                return ExportOpenDocument(application, part, targetDirectory, partNumber, displayName);
            }
            finally
            {
                // Этот маршрут сам открыл документ и сам его закрывает.
                document.Close();
            }
        }

        public static GeoExportResult ExportOpenDocument(ISwApplication application, ISwPart part,
            string targetDirectory, string? partNumber = null, string? displayName = null)
        {
            return ExportOpenDocumentCore(application, part, targetDirectory, partNumber, displayName,
                closeDocumentAfterExport: false);
        }

        public static GeoExportResult ExportAssemblyComponent(ISwApplication application, ISwPart part,
            string targetDirectory, string? partNumber = null, string? displayName = null)
        {
            return ExportOpenDocumentCore(application, part, targetDirectory, partNumber, displayName,
                closeDocumentAfterExport: true);
        }

        private static GeoExportResult ExportOpenDocumentCore(ISwApplication application, ISwPart part,
            string targetDirectory, string? partNumber, string? displayName, bool closeDocumentAfterExport)
        {
            if (application == null) throw new ArgumentNullException(nameof(application));
            if (part == null) throw new ArgumentNullException(nameof(part));
            if (string.IsNullOrWhiteSpace(targetDirectory))
                throw new InvalidOperationException("Не задана папка для GEO/DXF");

            var modelPath = part.Path;
            if (string.IsNullOrWhiteSpace(modelPath))
                throw new InvalidOperationException("Сначала сохраните деталь на диск: SolidWorks не экспортирует несохранённую модель");

            var previousActive = application.Documents.Active;
            try
            {
                // ExportToDWG2 требует активную деталь. Для детали, загруженной как компонент
                // сборки, недостаточно наличия ModelDoc2 в памяти.
                application.Documents.Active = part;

                var activeConfiguration = part.Configurations.Active;
                partNumber = FirstNotEmpty(partNumber,
                    ReadProperty(part, "Обозначение", null),
                    ReadProperty(part, "Обозначение", activeConfiguration));
                displayName = FirstNotEmpty(displayName,
                    ReadProperty(part, "Наименование", null),
                    ReadProperty(part, "Наименование", activeConfiguration));
                var fileBaseName = BuildFileBaseName(modelPath, partNumber, displayName);
                var flatConfiguration = part.Configurations.OfType<ISwPartConfiguration>().FirstOrDefault(c =>
                    c.Name.Contains(FlatConfigurationMarker, StringComparison.OrdinalIgnoreCase));

                var tempDirectory = Path.Combine(Path.GetTempPath(), "Agrovent.Geo", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDirectory);
                var tempDxf = Path.Combine(tempDirectory, "flat.dxf");
                try
                {
                    var nativeThickness = GetNativeThickness(part);
                    PrepareFlatPattern(part, flatConfiguration);
                    double thickness;
                    var exported = false;
                    if (nativeThickness > 0)
                    {
                        thickness = nativeThickness;
                        // В xCAD 0.8.3 нет обёртки экспорта развёртки с этими параметрами.
                        exported = part.Part.ExportToDWG2(tempDxf, modelPath,
                            (int)swExportToDWG_e.swExportToDWG_ExportSheetMetal, true, null,
                            false, false, ExportGeometry, null) && File.Exists(tempDxf);
                    }
                    else
                    {
                        thickness = 0;
                    }

                    if (!exported)
                    {
                        if (flatConfiguration == null)
                            throw new NotSupportedException(
                                "Деталь не имеет рабочей штатной развёртки и конфигурации с «разв» в имени");
                        thickness = ReadThicknessProperty(part, flatConfiguration);
                        if (!(thickness > 0) && nativeThickness > 0)
                            thickness = nativeThickness;
                        ExportFlatConfiguration(application, part, flatConfiguration, tempDxf);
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
                    if (activeConfiguration != null
                        && !string.Equals(part.Configurations.Active?.Name, activeConfiguration.Name,
                            StringComparison.OrdinalIgnoreCase))
                        part.Configurations.Active = activeConfiguration;
                }
            }
            finally
            {
                if (previousActive != null && !previousActive.Equals(part))
                    application.Documents.Active = previousActive;

                // Пакетная генерация из сборки не должна оставлять отдельное окно для каждой
                // детали. Сначала восстанавливаем сборку, затем закрываем документ компонента.
                // При генерации одиночной детали её документ остаётся открытым.
                if (closeDocumentAfterExport)
                    part.Close();
            }
        }

        private static void PrepareFlatPattern(ISwPart part, ISwPartConfiguration? flatConfiguration)
        {
            // Bending означает развёртку через пользовательскую конфигурацию: штатный
            // ExportToDWG2 сам не переключится на неё и может выгрузить согнутую модель.
            var hasBending = part.Features.OfType<Xarial.XCad.SolidWorks.Features.ISwFeature>()
                .Any(f => string.Equals(f.Feature.GetTypeName2(), "bending",
                    StringComparison.OrdinalIgnoreCase));
            if (hasBending && flatConfiguration != null
                && !string.Equals(part.Configurations.Active?.Name, flatConfiguration.Name,
                    StringComparison.OrdinalIgnoreCase))
                part.Configurations.Active = flatConfiguration;

            foreach (var feature in part.Features.OfType<Xarial.XCad.SolidWorks.Features.ISwFeature>())
            {
                var swFeature = feature.Feature;
                if (!string.Equals(swFeature.GetTypeName2(), "FlatPattern", StringComparison.OrdinalIgnoreCase))
                    continue;

                // xCAD 0.8.3 не предоставляет FlatPatternFeatureData.MergeFace.
                if (swFeature.GetDefinition() is not FlatPatternFeatureData flatPatternData)
                    throw new InvalidOperationException("Не удалось получить параметры FlatPattern");
                if (flatPatternData.MergeFace)
                    continue;

                flatPatternData.MergeFace = true;
                if (!swFeature.ModifyDefinition(flatPatternData, part.Model, null))
                    throw new InvalidOperationException(
                        "SolidWorks не применил MergeFace для FlatPattern; экспорт остановлен");
            }
        }

        private static void ExportFlatConfiguration(ISwApplication application, ISwPart part,
            ISwPartConfiguration flatConfiguration, string dxfPath)
        {
            var originalConfiguration = part.Configurations.Active;
            ISwDrawing? drawing = null;
            try
            {
                part.Configurations.Active = flatConfiguration;
                drawing = application.Documents.NewDrawing() as ISwDrawing
                    ?? throw new InvalidOperationException("SolidWorks не создал временный чертёж");

                // Для ручной плоской конфигурации используется вид спереди; масштаб строго 1:1.
                // CHECK: ориентацию нестандартных ручных конфигураций нужно проверить на реальных деталях.
                var modelView = part.ModelViews[StandardViewType_e.Front];
                var view = drawing.Sheets.Active.DrawingViews.CreateModelViewBased(modelView) as ISwDrawingView
                    ?? throw new InvalidOperationException("Не удалось создать вид плоской конфигурации на чертеже");
                view.Scale = new Scale(1.0, 1.0);
                view.ReferencedConfiguration = flatConfiguration;
                // Специального свойства примечаний сгибов в xCAD 0.8.3 нет.
                view.DrawingView.ShowSheetMetalBendNotes = false;
                view.Update();

                drawing.SaveAs(dxfPath);
                if (!File.Exists(dxfPath))
                    throw new InvalidOperationException("SolidWorks не сохранил DXF плоской конфигурации");
            }
            finally
            {
                drawing?.Close();
                if (originalConfiguration != null
                    && !string.Equals(originalConfiguration.Name, flatConfiguration.Name, StringComparison.OrdinalIgnoreCase))
                    part.Configurations.Active = originalConfiguration;
            }
        }

        private static double GetNativeThickness(ISwPart part)
        {
            foreach (var feature in part.Features.OfType<Xarial.XCad.SolidWorks.Features.ISwFeature>())
            {
                try
                {
                    // xCAD не предоставляет толщину SheetMetalFeatureData.
                    if (feature.Feature.GetDefinition() is SheetMetalFeatureData sheetMetal)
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

        private static double ReadThicknessProperty(ISwPart part, ISwConfiguration configuration)
        {
            foreach (var property in new[] { "Заготовка - толщина(мм)", "Толщина листового металла" })
            {
                var value = FirstNotEmpty(ReadProperty(part, property, configuration),
                    ReadProperty(part, property, null));
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.GetCultureInfo("ru-RU"), out var result)
                    || double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
                    return result;
            }
            return 0;
        }

        private static string? ReadProperty(ISwDocument document, string property,
            ISwConfiguration? configuration)
        {
            try
            {
                var properties = configuration == null ? document.Properties : configuration.Properties;
                var value = properties.FirstOrDefault(p =>
                    string.Equals(p.Name, property, StringComparison.OrdinalIgnoreCase))?.Value?.ToString();
                return string.IsNullOrWhiteSpace(value) ? null : value;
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
