using Agrovent.BatchHelper.Options;
using Agrovent.BatchHelper.Services;
using Agrovent.DAL;
using Agrovent.Geo;
using AgroventInfrastructure;
using AgroventInfrastructure.Entities.Components;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>WriteGeo: StorageModel последней/указанной версии -> GEO+DXF в папке станка.</summary>
    public sealed class WriteGeoJobHandler : IJobHandler
    {
        private readonly DataContext _context;
        private readonly PlacementService _placements;
        private readonly MachineFileIndexService _machineFiles;
        private readonly PlacementOptions _options;
        private readonly SolidWorksSessionService _solidWorks;
        private readonly ILogger<WriteGeoJobHandler> _logger;

        #region CTOR
        public WriteGeoJobHandler(DataContext context, PlacementService placements,
            MachineFileIndexService machineFiles, IOptions<PlacementOptions> options,
            SolidWorksSessionService solidWorks, ILogger<WriteGeoJobHandler> logger)
        {
            _context = context;
            _placements = placements;
            _machineFiles = machineFiles;
            _options = options.Value;
            _solidWorks = solidWorks;
            _logger = logger;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type => AGR_JobType_e.WriteGeo;
        #endregion

        #region METHODS
        public async Task HandleAsync(Job job, CancellationToken ct)
        {
            var payload = UpdatePlacementPayload.Parse(job.Payload);
            var versionId = payload.ComponentVersionId ?? job.ComponentVersionId;
            if (versionId is null or <= 0)
                throw new FatalJobException("WriteGeo: укажите componentVersionId в Payload");
            if (string.IsNullOrWhiteSpace(_options.MachineRoot))
                throw new FatalJobException("WriteGeo: не настроен Placements:MachineRoot");
            if (!Directory.Exists(_options.MachineRoot))
                throw new IOException($"Папка станка недоступна: {_options.MachineRoot}");

            var version = await _context.ComponentVersions
                    .Include(v => v.Component)
                    .Include(v => v.Files)
                    .FirstOrDefaultAsync(v => v.Id == versionId.Value, ct)
                ?? throw new FatalJobException($"WriteGeo: ComponentVersion Id={versionId} не найдена");
            var component = version.Component;
            if (version.ComponentType is not (AGR_ComponentType_e.Part or AGR_ComponentType_e.SheetMetallPart))
                throw new FatalJobException($"WriteGeo: {component.PartNumber} v{version.Version} не является деталью");
            var storageModel = version.Files.FirstOrDefault(f => f.FileType == AGR_FileType_e.StorageModel)
                ?? throw new FatalJobException($"WriteGeo: у {component.PartNumber} v{version.Version} нет StorageModel");
            var sourcePath = AGR_StoragePaths.ResolveExistingFilePath(
                component.StorageGuid, version.Version, Path.GetFileName(storageModel.FilePath), storageModel.FilePath);
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
                throw new FatalJobException($"WriteGeo: исходная модель не найдена: {storageModel.FilePath}");

            GeoExportResult exported;
            try
            {
                // Все задания используют один постоянный SolidWorks на выделенном STA-потоке.
                exported = await _solidWorks.RunAsync(application =>
                    SolidWorksGeoExporter.ExportFile(application, sourcePath,
                        _options.MachineRoot!, component.PartNumber, version.Name), ct);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or FileNotFoundException)
            {
                throw new FatalJobException($"WriteGeo: {component.PartNumber} v{version.Version}: {ex.Message}");
            }

            await RegisterAsync(version, exported.GeoPath, job.Id, ct);
            await RegisterAsync(version, exported.DxfPath, job.Id, ct);
            var outdated = await _placements.MarkPreviousVersionsOutdatedAsync(
                component.Id, version.Version, AGR_PlacementTarget_e.Machine, ct);
            _logger.LogInformation(
                "WriteGeo: {PartNumber} v{Version}: GEO+DXF созданы, контуров {Contours}, габариты {Width:F3} x {Height:F3} мм, прежних размещений Outdated {Outdated}",
                component.PartNumber, version.Version, exported.ContourCount, exported.Width, exported.Height, outdated);
        }

        private Task RegisterAsync(ComponentVersion version, string path, long jobId, CancellationToken ct)
        {
            // Общий маршрут с ручными файлами: зеркало, журнал, хеш и Placement.
            // Версия здесь передаётся явно, чтобы задание старой версии не привязалось к новой.
            return _machineFiles.IndexExportedFileAsync(path, version.Id, jobId, ct);
        }

        #endregion
    }
}
