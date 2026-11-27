using Agrovent.BatchHelper.Options;
using Agrovent.BatchHelper.Services;
using Agrovent.DAL;
using AgroventInfrastructure;
using AgroventInfrastructure.Entities.Components;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Обновление целевых папок (этап 2.4): копирование файлов версии в папку производства
    /// + запись размещений и хешей в ArtifactPlacements.
    ///
    /// Режимы (Payload): {"componentVersionId": N} — все зарегистрированные файлы хранилища
    /// версии (StorageModel/StorageDrawing — решение KN 2026-11-26) или точечно
    /// {"componentFileId": N, "target": "Production"|"Machine"}.
    ///
    /// Конвенции путей: Production = ProductionRoot\&lt;PartNumber&gt;\&lt;имя файла&gt; (как в add-in,
    /// ComponentVersionService.CopyFilesToProdAsync); Machine = MachineRoot\«Обозначение.Наименование.расширение».
    /// Machine до этапа 2.3 не настраивается (Placements:MachineRoot пуст) — задания с этой целью
    /// падают фатально с понятным текстом.
    ///
    /// Ошибки: недоступность хранилища/целевой папки (сеть) — повторяемые; отсутствие
    /// исходного файла при доступном хранилище — фатально (сам не появится).
    /// После успешного размещения размещения прежних версий компонента помечаются Outdated.
    /// </summary>
    public class UpdatePlacementJobHandler : IJobHandler
    {
        private readonly DataContext _context;
        private readonly PlacementService _placements;
        private readonly PlacementOptions _options;
        private readonly ILogger<UpdatePlacementJobHandler> _logger;

        #region CTOR
        public UpdatePlacementJobHandler(DataContext context, PlacementService placements,
            IOptions<PlacementOptions> options, ILogger<UpdatePlacementJobHandler> logger)
        {
            _context = context;
            _placements = placements;
            _options = options.Value;
            _logger = logger;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type => AGR_JobType_e.UpdatePlacement;
        #endregion

        #region METHODS
        public async Task HandleAsync(Job job, CancellationToken ct)
        {
            var payload = UpdatePlacementPayload.Parse(job.Payload);
            if (payload.ComponentVersionId == null && payload.ComponentFileId == null)
                throw new FatalJobException(
                    "UpdatePlacement: укажите componentVersionId или componentFileId в Payload");

            var target = payload.GetTarget();
            var targetRoot = GetTargetRoot(target);

            // Хранилище недоступно (сеть) — повторяемая ошибка; отдельные пропавшие файлы — фатально.
            var storageRoot = AGR_Options.StorageRootFolderPath;
            if (!string.IsNullOrEmpty(storageRoot) && !Directory.Exists(storageRoot))
                throw new IOException($"Хранилище недоступно: {storageRoot}");

            var (version, files) = await LoadFilesAsync(payload, ct);
            if (files.Count == 0)
            {
                _logger.LogWarning(
                    "У версии {VersionId} ({PartNumber} v{Version}) нет зарегистрированных файлов хранилища — нечего размещать",
                    version.Id, version.Component.PartNumber, version.Version);
                return;
            }

            var component = version.Component;
            var copied = 0;
            var alreadyActual = 0;
            var missing = new List<string>();

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();

                var sourcePath = AGR_StoragePaths.ResolveExistingFilePath(
                    component.StorageGuid, version.Version, Path.GetFileName(file.FilePath), file.FilePath);
                if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
                {
                    missing.Add(Path.GetFileName(file.FilePath));
                    _logger.LogWarning("Исходный файл не найден: ComponentFile Id={FileId}, путь {Path}",
                        file.Id, file.FilePath);
                    continue;
                }

                var targetPath = GetTargetPath(target, targetRoot, component, version, sourcePath);
                if (await _placements.PlaceAsync(file, sourcePath, targetPath, target, ct))
                    copied++;
                else
                    alreadyActual++;
            }

            if (missing.Count > 0)
                throw new FatalJobException(
                    $"UpdatePlacement: исходные файлы не найдены ({missing.Count} из {files.Count}): " +
                    string.Join(", ", missing));

            var outdated = await _placements.MarkPreviousVersionsOutdatedAsync(
                component.Id, version.Version, target, ct);

            _logger.LogInformation(
                "UpdatePlacement: {PartNumber} v{Version} -> {Target}: скопировано {Copied}, актуальных {Actual}, " +
                "прежних версий помечено Outdated {Outdated}",
                component.PartNumber, version.Version, target, copied, alreadyActual, outdated);
        }

        /// <summary>Файлы для размещения: одна запись (точечный режим) или Storage-файлы версии.</summary>
        private async Task<(ComponentVersion Version, List<ComponentFile> Files)> LoadFilesAsync(
            UpdatePlacementPayload payload, CancellationToken ct)
        {
            if (payload.ComponentFileId.HasValue)
            {
                var file = await _context.ComponentFiles
                        .Include(f => f.ComponentVersion)
                        .ThenInclude(v => v.Component)
                        .FirstOrDefaultAsync(f => f.Id == payload.ComponentFileId.Value, ct)
                    ?? throw new FatalJobException(
                        $"UpdatePlacement: ComponentFile Id={payload.ComponentFileId} не найден");
                return (file.ComponentVersion, new List<ComponentFile> { file });
            }

            var version = await _context.ComponentVersions
                    .Include(v => v.Component)
                    .Include(v => v.Files)
                    .FirstOrDefaultAsync(v => v.Id == payload.ComponentVersionId!.Value, ct)
                ?? throw new FatalJobException(
                    $"UpdatePlacement: ComponentVersion Id={payload.ComponentVersionId} не найдена");

            var files = version.Files
                .Where(f => f.FileType is AGR_FileType_e.StorageModel or AGR_FileType_e.StorageDrawing)
                .ToList();
            return (version, files);
        }

        /// <summary>Корень целевой папки; не настроен — фатально (конфигурация, повтор не поможет).</summary>
        private string GetTargetRoot(AGR_PlacementTarget_e target) => target switch
        {
            AGR_PlacementTarget_e.Production when !string.IsNullOrWhiteSpace(_options.ProductionRoot)
                => _options.ProductionRoot,
            AGR_PlacementTarget_e.Production
                => throw new FatalJobException("UpdatePlacement: не настроен Placements:ProductionRoot"),
            AGR_PlacementTarget_e.Machine when !string.IsNullOrWhiteSpace(_options.MachineRoot)
                => _options.MachineRoot!,
            AGR_PlacementTarget_e.Machine
                => throw new FatalJobException(
                    "UpdatePlacement: цель Machine не настроена (Placements:MachineRoot пуст — до этапа 2.3)"),
            _ => throw new FatalJobException($"UpdatePlacement: неизвестная цель {target}")
        };

        /// <summary>
        /// Целевой путь копии. Production: корень\PartNumber\имя файла (конвенция add-in).
        /// Machine: корень\«Обозначение.Наименование.расширение» (маска станочника).
        /// </summary>
        private static string GetTargetPath(AGR_PlacementTarget_e target, string targetRoot,
            Component component, ComponentVersion version, string sourcePath)
        {
            if (target == AGR_PlacementTarget_e.Machine)
            {
                var name = $"{component.PartNumber}.{version.Name}{Path.GetExtension(sourcePath)}";
                foreach (var invalid in Path.GetInvalidFileNameChars())
                    name = name.Replace(invalid, '_');
                return Path.Combine(targetRoot, name);
            }
            return Path.Combine(targetRoot, component.PartNumber, Path.GetFileName(sourcePath));
        }
        #endregion
    }
}
