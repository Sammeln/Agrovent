using Agrovent.DAL;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;
using System.Drawing;
using System.Drawing.Imaging;

namespace Agrovent.Dispatcher.Services
{
    /// <summary>
    /// Состояние ячейки статуса артефакта (хранилище / производство / станок).
    /// Текст и CSS-класс вычисляются на странице.
    /// </summary>
    public enum StatusCell_e
    {
        None,        // — (нет такого артефакта у версии)
        Ok,          // файл есть / копия совпадает по хешу
        Present,     // GEO найден в папке станка, но ещё не связан с хешем экспорта
        NotPlaced,   // файл в хранилище есть, размещения нет
        Outdated,    // копия устарела
        Missing      // копия пропала из целевой папки
    }

    /// <summary>Строка вкладки «Компоненты»: компонент + статусы артефактов последней версии.</summary>
    public class ComponentStatusRow
    {
        public int ComponentId { get; set; }
        public string PartNumber { get; set; } = string.Empty;
        public int? LatestVersionId { get; set; }
        public int? LatestVersionNumber { get; set; }
        public string? Name { get; set; }
        public AGR_ComponentType_e? ComponentType { get; set; }
        public DateTime? VersionUpdatedAt { get; set; }

        /// <summary>Превью последней версии, конвертированное в PNG (в БД — BMP-байты из SW).</summary>
        public byte[]? PreviewPng { get; set; }

        public bool HasArticle { get; set; }
        public int? Article { get; set; }
        public bool InMatchQueue { get; set; }

        public StatusCell_e StorageModel { get; set; }
        public StatusCell_e StorageDrawing { get; set; }
        public StatusCell_e ProductionModel { get; set; }
        public StatusCell_e ProductionDrawing { get; set; }
        public StatusCell_e Machine { get; set; }

        /// <summary>Дата сохранения исходного файла последней версии в PDM.</summary>
        public DateTime? StorageModelSavedAt { get; set; }
        public DateTime? StorageDrawingSavedAt { get; set; }

        /// <summary>Дата сохранения исходника той версии, копия которой находится в PROD.</summary>
        public DateTime? ProductionModelSavedAt { get; set; }
        public DateTime? ProductionDrawingSavedAt { get; set; }
        public int? ProductionModelVersion { get; set; }
        public int? ProductionDrawingVersion { get; set; }

        /// <summary>Дата и версия зарегистрированного GEO; для устаревшего GEO — прежней версии.</summary>
        public DateTime? MachineSavedAt { get; set; }
        public int? MachineVersion { get; set; }

        /// <summary>
        /// Фильтр «требуют внимания»: любой артефакт PDM без актуальной копии PROD,
        /// ошибка GEO или очередь ручного разбора артикулов.
        /// </summary>
        public bool NeedsAttention =>
            InMatchQueue
            || ProductionModel is StatusCell_e.NotPlaced or StatusCell_e.Outdated or StatusCell_e.Missing
            || ProductionDrawing is StatusCell_e.NotPlaced or StatusCell_e.Outdated or StatusCell_e.Missing
            || Machine is StatusCell_e.Outdated or StatusCell_e.Missing;

        /// <summary>Можно ставить задание UpdatePlacement: есть последняя версия с файлами хранилища.</summary>
        public bool CanUpdatePlacement =>
            LatestVersionId != null
            && (StorageModel == StatusCell_e.Ok || StorageDrawing == StatusCell_e.Ok);

        /// <summary>Можно запросить GEO/DXF: деталь (в т.ч. нелистовая с «Развертка») имеет исходную 3D-модель.</summary>
        public bool CanGenerateGeo => LatestVersionId != null && StorageModel == StatusCell_e.Ok
            && ComponentType is AGR_ComponentType_e.Part or AGR_ComponentType_e.SheetMetallPart;

        public bool CanSelect => CanUpdatePlacement || CanGenerateGeo;
    }

    /// <summary>
    /// Статусы компонентов для вкладки «Компоненты» (этап 2.7).
    /// Read-only по ядру: последняя версия, файлы хранилища, размещения, артикул, очередь разбора.
    /// </summary>
    public class ComponentStatusService
    {
        private readonly IDbContextFactory<DataContext> _factory;

        #region CTOR
        public ComponentStatusService(IDbContextFactory<DataContext> factory)
        {
            _factory = factory;
        }
        #endregion

        #region METHODS
        /// <summary>
        /// Карточки компонентов. Фильтр «требуют внимания» — вычисляемый,
        /// поэтому статусы считаются для всех найденных строк, пейджинг применяется после фильтра.
        /// </summary>
        public async Task<ComponentStatusResult> GetRowsAsync(string? search, bool needsAttentionOnly, int take, CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);

            // Последняя версия каждого компонента (LATERAL-проекция).
            var latestQuery = db.Components
                .Select(c => new
                {
                    c.Id,
                    c.PartNumber,
                    Latest = c.Versions
                        .OrderByDescending(v => v.Version)
                        .Select(v => new
                        {
                            v.Id,
                            v.Version,
                            v.Name,
                            v.ComponentType,
                            v.AvaArticleArticle,
                            v.UpdatedAt,
                            v.CreatedAt
                        })
                        .FirstOrDefault()
                });

            // Покупные и прочие компоненты в Dispatcher не отображаются.
            latestQuery = latestQuery.Where(x => x.Latest == null
                || (x.Latest.ComponentType != AGR_ComponentType_e.Purchased
                    && x.Latest.ComponentType != AGR_ComponentType_e.NA));

            if (!string.IsNullOrWhiteSpace(search))
            {
                var pattern = $"%{search.Trim()}%";
                latestQuery = latestQuery.Where(x =>
                    EF.Functions.ILike(x.PartNumber, pattern)
                    || (x.Latest != null && EF.Functions.ILike(x.Latest.Name, pattern)));
            }

            // Свежие версии — сверху; компоненты без версий — в конец (в PG NULLS идут первыми при DESC).
            var latest = await latestQuery
                .OrderByDescending(x => x.Latest != null)
                .ThenByDescending(x => x.Latest != null ? (DateTime?)(x.Latest.UpdatedAt ?? x.Latest.CreatedAt) : null)
                .ToListAsync(ct);
            var snapshots = latest.Select(x => new ComponentVersionSnapshot
            {
                ComponentId = x.Id,
                PartNumber = x.PartNumber,
                VersionId = x.Latest?.Id,
                VersionNumber = x.Latest?.Version,
                Name = x.Latest?.Name,
                ComponentType = x.Latest?.ComponentType,
                AvaArticleArticle = x.Latest?.AvaArticleArticle,
                VersionUpdatedAt = x.Latest != null ? x.Latest.UpdatedAt ?? x.Latest.CreatedAt : null
            }).ToList();

            return await BuildRowsAsync(db, snapshots, needsAttentionOnly, take, ct);
        }

        /// <summary>
        /// Карточки точных версий состава изделия. Порядок versionIds сохраняется,
        /// внешние более новые версии тех же компонентов не подставляются.
        /// </summary>
        public async Task<ComponentStatusResult> GetRowsForVersionsAsync(
            IReadOnlyCollection<int> versionIds, CancellationToken ct = default)
        {
            var orderedVersionIds = versionIds.Distinct().ToList();
            if (orderedVersionIds.Count == 0)
                return new ComponentStatusResult();

            await using var db = await _factory.CreateDbContextAsync(ct);
            var snapshots = await db.ComponentVersions
                .AsNoTracking()
                .Where(v => orderedVersionIds.Contains(v.Id))
                .Select(v => new ComponentVersionSnapshot
                {
                    ComponentId = v.ComponentId,
                    PartNumber = v.Component.PartNumber,
                    VersionId = v.Id,
                    VersionNumber = v.Version,
                    Name = v.Name,
                    ComponentType = v.ComponentType,
                    AvaArticleArticle = v.AvaArticleArticle,
                    VersionUpdatedAt = v.UpdatedAt ?? v.CreatedAt
                })
                .ToListAsync(ct);
            var order = orderedVersionIds.Select((id, index) => new { id, index })
                .ToDictionary(x => x.id, x => x.index);
            snapshots = snapshots.OrderBy(x => order[x.VersionId!.Value]).ToList();

            return await BuildRowsAsync(db, snapshots, false, int.MaxValue, ct);
        }

        private static async Task<ComponentStatusResult> BuildRowsAsync(DataContext db,
            IReadOnlyList<ComponentVersionSnapshot> snapshots, bool needsAttentionOnly, int take,
            CancellationToken ct)
        {
            var versionIds = snapshots.Where(x => x.VersionId != null).Select(x => x.VersionId!.Value).ToList();
            var componentIds = snapshots.Select(x => x.ComponentId).ToList();

            // Файлы хранилища последних версий: хеш нужен для сверки, LastModified — для карточки.
            var files = await db.ComponentFiles
                .Where(f => versionIds.Contains(f.ComponentVersionId))
                .Select(f => new FileSnapshot
                {
                    Id = f.Id,
                    ComponentVersionId = f.ComponentVersionId,
                    FileType = f.FileType,
                    Hash = f.Hash,
                    LastModified = f.LastModified
                })
                .ToListAsync(ct);

            var fileIds = files.Select(f => f.Id).ToList();

            // Размещения файлов последних версий (PROD и станок).
            var currentPlacements = await db.ArtifactPlacements
                .Where(p => fileIds.Contains(p.ComponentFileId))
                .Select(p => new PlacementSnapshot
                {
                    ComponentFileId = p.ComponentFileId,
                    Target = p.Target,
                    State = p.State,
                    Hash = p.Hash,
                    ComponentId = p.ComponentFile.ComponentVersion.ComponentId,
                    ComponentVersionId = p.ComponentFile.ComponentVersionId,
                    VersionNumber = p.ComponentFile.ComponentVersion.Version,
                    FileType = p.ComponentFile.FileType,
                    FileLastModified = p.ComponentFile.LastModified
                })
                .ToListAsync(ct);

            // В PROD может оставаться копия прежней версии, когда для последней версии
            // записи размещения ещё нет. Такие размещения нужны для красного статуса «устарел»
            // и для отображения фактической версии/даты файла в колонке PROD.
            var previousProductionPlacements = await db.ArtifactPlacements
                .Where(p => p.Target == AGR_PlacementTarget_e.Production
                            && componentIds.Contains(p.ComponentFile.ComponentVersion.ComponentId)
                            && !versionIds.Contains(p.ComponentFile.ComponentVersionId)
                            && (p.ComponentFile.FileType == AGR_FileType_e.StorageModel
                                || p.ComponentFile.FileType == AGR_FileType_e.StorageDrawing))
                .Select(p => new PlacementSnapshot
                {
                    ComponentFileId = p.ComponentFileId,
                    Target = p.Target,
                    State = p.State,
                    Hash = p.Hash,
                    ComponentId = p.ComponentFile.ComponentVersion.ComponentId,
                    ComponentVersionId = p.ComponentFile.ComponentVersionId,
                    VersionNumber = p.ComponentFile.ComponentVersion.Version,
                    FileType = p.ComponentFile.FileType,
                    FileLastModified = p.ComponentFile.LastModified
                })
                .ToListAsync(ct);

            var productionPlacements = currentPlacements
                .Where(p => p.Target == AGR_PlacementTarget_e.Production)
                .Concat(previousProductionPlacements)
                .ToList();

            // Компоненты в очереди ручного разбора артикулов.
            var queuedComponentIds = (await db.ArticleMatchQueue
                .Where(q => q.Status == AGR_MatchQueueStatus_e.Pending && componentIds.Contains(q.ComponentId))
                .Select(q => q.ComponentId)
                .ToListAsync(ct))
                .ToHashSet();

            // GEO прежних версий: после появления новой версии это сигнал «устарел».
            // Дату и версию сохраняем для отображения в блоке GEO карточки.
            var previousGeoFiles = await db.ComponentFiles
                .Where(f => f.FileType == AGR_FileType_e.MachineGeo
                            && componentIds.Contains(f.ComponentVersion.ComponentId)
                            && !versionIds.Contains(f.ComponentVersionId))
                .Select(f => new GeoFileSnapshot
                {
                    ComponentId = f.ComponentVersion.ComponentId,
                    ComponentVersionId = f.ComponentVersionId,
                    VersionNumber = f.ComponentVersion.Version,
                    LastModified = f.LastModified
                })
                .ToListAsync(ct);

            var previousGeoByComponent = previousGeoFiles
                .GroupBy(f => f.ComponentId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.VersionNumber).First());

            // Основной источник GEO: зеркало фактических файлов, включая ручные действия в общей папке.
            var partNumbers = snapshots.Select(x => x.PartNumber).ToList();
            var machineGeoFiles = await db.MachineFiles
                .Where(f => f.IsPresent && f.Extension == ".geo"
                            && ((f.ComponentId != null && componentIds.Contains(f.ComponentId.Value))
                                || (f.PartNumber != null && partNumbers.Contains(f.PartNumber))))
                .Select(f => new MachineGeoFileSnapshot
                {
                    ComponentId = f.ComponentId,
                    PartNumber = f.PartNumber,
                    ComponentVersionId = f.ComponentVersionId,
                    VersionNumber = f.ComponentVersion != null ? (int?)f.ComponentVersion.Version : null,
                    LastWriteTime = f.LastWriteTime,
                    LastSeenAt = f.LastSeenAt
                })
                .ToListAsync(ct);

            // Состояние фоновой синхронизации для панели над карточками.
            var lastGeoSync = await db.Jobs
                .Where(j => j.Type == AGR_JobType_e.SyncMachineFiles)
                .OrderByDescending(j => j.CreatedAt)
                .Select(j => new { j.Status, j.Error, j.FinishedAt })
                .FirstOrDefaultAsync(ct);
            var lastCompletedGeoSync = await db.Jobs
                .Where(j => j.Type == AGR_JobType_e.SyncMachineFiles && j.Status == AGR_JobStatus_e.Done)
                .OrderByDescending(j => j.FinishedAt)
                .Select(j => new { j.FinishedAt })
                .FirstOrDefaultAsync(ct);
            var hasMirrorFiles = await db.MachineFiles.AnyAsync(ct);
            var mirrorLastSeenAt = await db.MachineFiles.MaxAsync(f => (DateTime?)f.LastSeenAt, ct);
            var geoIndexReady = lastCompletedGeoSync != null || hasMirrorFiles;
            var geoIndexRefreshing = lastGeoSync != null
                && (lastGeoSync.Status == AGR_JobStatus_e.Pending || lastGeoSync.Status == AGR_JobStatus_e.Running);
            var geoIndexUpdatedAt = lastCompletedGeoSync?.FinishedAt ?? mirrorLastSeenAt;
            var geoIndexError = lastGeoSync?.Status == AGR_JobStatus_e.Failed ? lastGeoSync.Error : null;

            var rows = new List<ComponentStatusRow>(snapshots.Count);
            foreach (var x in snapshots)
            {
                var row = new ComponentStatusRow
                {
                    ComponentId = x.ComponentId,
                    PartNumber = x.PartNumber,
                    LatestVersionId = x.VersionId,
                    LatestVersionNumber = x.VersionNumber,
                    Name = x.Name,
                    ComponentType = x.ComponentType,
                    VersionUpdatedAt = x.VersionUpdatedAt,
                    HasArticle = x.AvaArticleArticle != null,
                    Article = x.AvaArticleArticle,
                    InMatchQueue = queuedComponentIds.Contains(x.ComponentId)
                };

                if (x.VersionId != null)
                {
                    var versionFiles = files.Where(f => f.ComponentVersionId == x.VersionId.Value).ToList();
                    var modelFile = versionFiles.FirstOrDefault(f => f.FileType == AGR_FileType_e.StorageModel);
                    var drawingFile = versionFiles.FirstOrDefault(f => f.FileType == AGR_FileType_e.StorageDrawing);
                    var geoFile = versionFiles.FirstOrDefault(f => f.FileType == AGR_FileType_e.MachineGeo);
                    var componentPlacements = productionPlacements.Where(p => p.ComponentId == x.ComponentId).ToList();

                    row.StorageModel = modelFile != null ? StatusCell_e.Ok : StatusCell_e.None;
                    row.StorageDrawing = drawingFile != null ? StatusCell_e.Ok : StatusCell_e.None;
                    row.StorageModelSavedAt = modelFile?.LastModified;
                    row.StorageDrawingSavedAt = drawingFile?.LastModified;

                    var productionModel = ResolveProduction(modelFile, x.VersionNumber!.Value, componentPlacements);
                    row.ProductionModel = productionModel.State;
                    row.ProductionModelSavedAt = productionModel.SavedAt;
                    row.ProductionModelVersion = productionModel.VersionNumber;

                    var productionDrawing = ResolveProduction(drawingFile, x.VersionNumber!.Value, componentPlacements);
                    row.ProductionDrawing = productionDrawing.State;
                    row.ProductionDrawingSavedAt = productionDrawing.SavedAt;
                    row.ProductionDrawingVersion = productionDrawing.VersionNumber;

                    row.Machine = MachineCell(geoFile, currentPlacements);
                    if (geoFile != null && row.Machine != StatusCell_e.None)
                    {
                        row.MachineSavedAt = geoFile.LastModified;
                        row.MachineVersion = x.VersionNumber;
                    }
                }

                rows.Add(row);
            }

            // Для карточки выбираем самый свежий GEO по LastWriteTime.
            // Связанная текущая версия — Ok, прежняя — Outdated, найденный по обозначению
            // несвязанный файл — Present. До первой сверки действует прежний fallback ComponentFiles.
            foreach (var row in rows)
            {
                var mirrorGeo = machineGeoFiles
                    .Where(f => f.ComponentId == row.ComponentId
                        || (f.ComponentId == null
                            && string.Equals(f.PartNumber, row.PartNumber, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(f => f.LastWriteTime ?? f.LastSeenAt)
                    .FirstOrDefault();
                if (mirrorGeo != null)
                {
                    row.MachineSavedAt = mirrorGeo.LastWriteTime;
                    row.MachineVersion = mirrorGeo.VersionNumber;
                    if (mirrorGeo.ComponentId == row.ComponentId && mirrorGeo.ComponentVersionId != null)
                    {
                        row.Machine = mirrorGeo.ComponentVersionId == row.LatestVersionId
                            ? StatusCell_e.Ok
                            : StatusCell_e.Outdated;
                    }
                    else
                    {
                        row.Machine = StatusCell_e.Present;
                    }
                }
                else if (row.Machine == StatusCell_e.None
                         && previousGeoByComponent.TryGetValue(row.ComponentId, out var previousGeo))
                {
                    row.Machine = StatusCell_e.Outdated;
                    row.MachineSavedAt = previousGeo.LastModified;
                    row.MachineVersion = previousGeo.VersionNumber;
                }
            }

            // Фильтр внимания применяем после выставления Outdated по прежней версии GEO.
            var filtered = needsAttentionOnly ? rows.Where(r => r.NeedsAttention).ToList() : rows;
            var page = filtered.Take(take).ToList();

            // Превью догружаем только для показываемой страницы: BMP в БД тяжёлые, тянуть все нельзя.
            var pageVersionIds = page.Where(r => r.LatestVersionId != null).Select(r => r.LatestVersionId!.Value).ToList();
            if (pageVersionIds.Count > 0)
            {
                var previews = await db.ComponentVersions
                    .Where(v => pageVersionIds.Contains(v.Id) && v.PreviewImage != null)
                    .Select(v => new { v.Id, v.PreviewImage })
                    .ToListAsync(ct);
                var previewByVersion = previews.ToDictionary(x => x.Id, x => BmpToPng(x.PreviewImage!));
                foreach (var row in page)
                {
                    if (row.LatestVersionId != null
                        && previewByVersion.TryGetValue(row.LatestVersionId.Value, out var png)
                        && png != null)
                    {
                        row.PreviewPng = png;
                    }
                }
            }

            return new ComponentStatusResult
            {
                Rows = page,
                TotalCount = filtered.Count,
                AttentionCount = rows.Count(r => r.NeedsAttention),
                MachineGeoIndexReady = geoIndexReady,
                MachineGeoIndexRefreshing = geoIndexRefreshing,
                MachineGeoIndexUpdatedAt = geoIndexUpdatedAt,
                MachineGeoIndexError = geoIndexError
            };
        }

        /// <summary>Состояние копии PROD с приоритетом фактического сравнения хешей.</summary>
        private static ProductionFileStatus ResolveProduction(FileSnapshot? source, int currentVersion,
            IReadOnlyCollection<PlacementSnapshot> componentPlacements)
        {
            if (source == null)
                return new ProductionFileStatus { State = StatusCell_e.None };

            // Если размещений несколько, сохраняем прежнее поведение: показываем худшее.
            var current = componentPlacements
                .Where(p => p.ComponentFileId == source.Id)
                .OrderByDescending(p => p.State == AGR_PlacementState_e.Missing)
                .ThenByDescending(p => p.State == AGR_PlacementState_e.Outdated)
                .FirstOrDefault();
            if (current != null)
                return ProductionCell(source, current);

            // Текущая версия ещё не размещалась: ищем наиболее свежую копию прежней версии.
            var previous = componentPlacements
                .Where(p => p.FileType == source.FileType && p.VersionNumber < currentVersion)
                .OrderByDescending(p => p.VersionNumber)
                .ThenByDescending(p => p.State == AGR_PlacementState_e.Missing)
                .ThenByDescending(p => p.State == AGR_PlacementState_e.Outdated)
                .FirstOrDefault();
            if (previous != null)
                return ProductionCell(source, previous);

            return new ProductionFileStatus { State = StatusCell_e.NotPlaced };
        }

        private static ProductionFileStatus ProductionCell(FileSnapshot source, PlacementSnapshot placement)
        {
            // Missing означает фактическое отсутствие копии: это предупреждение, а не «устарел».
            if (placement.State == AGR_PlacementState_e.Missing)
                return new ProductionFileStatus { State = StatusCell_e.Missing };

            StatusCell_e state;
            if (!string.IsNullOrWhiteSpace(source.Hash) && !string.IsNullOrWhiteSpace(placement.Hash))
            {
                // Хеш важнее номера версии: одинаковое содержимое считается актуальным.
                state = string.Equals(source.Hash, placement.Hash, StringComparison.OrdinalIgnoreCase)
                    ? StatusCell_e.Ok
                    : StatusCell_e.Outdated;
            }
            else if (placement.ComponentVersionId != source.ComponentVersionId)
            {
                // Без пары хешей более ранняя версия PROD считается устаревшей.
                state = StatusCell_e.Outdated;
            }
            else
            {
                state = placement.State switch
                {
                    AGR_PlacementState_e.Ok => StatusCell_e.Ok,
                    AGR_PlacementState_e.Outdated => StatusCell_e.Outdated,
                    _ => StatusCell_e.NotPlaced
                };
            }

            return new ProductionFileStatus
            {
                State = state,
                SavedAt = placement.FileLastModified,
                VersionNumber = placement.VersionNumber
            };
        }

        private static StatusCell_e MachineCell(FileSnapshot? geoFile, IReadOnlyCollection<PlacementSnapshot> placements)
        {
            if (geoFile == null)
                return StatusCell_e.None;

            var placement = placements
                .Where(p => p.ComponentFileId == geoFile.Id && p.Target == AGR_PlacementTarget_e.Machine)
                .OrderByDescending(p => p.State == AGR_PlacementState_e.Missing)
                .ThenByDescending(p => p.State == AGR_PlacementState_e.Outdated)
                .FirstOrDefault();
            if (placement == null)
                return StatusCell_e.None;
            if (placement.State == AGR_PlacementState_e.Missing)
                return StatusCell_e.Missing;

            if (!string.IsNullOrWhiteSpace(geoFile.Hash) && !string.IsNullOrWhiteSpace(placement.Hash))
            {
                return string.Equals(geoFile.Hash, placement.Hash, StringComparison.OrdinalIgnoreCase)
                    ? StatusCell_e.Ok
                    : StatusCell_e.Outdated;
            }

            return placement.State switch
            {
                AGR_PlacementState_e.Ok => StatusCell_e.Ok,
                AGR_PlacementState_e.Outdated => StatusCell_e.Outdated,
                _ => StatusCell_e.None
            };
        }

        /// <summary>
        /// BMP-байты превью из SW -> PNG. При любой проблеме (битые данные, экзотический формат)
        /// возвращает null: превью — декоративная функция, карточка не должна падать.
        /// </summary>
        private static byte[]? BmpToPng(byte[] bmp)
        {
            try
            {
                using var inStream = new MemoryStream(bmp);
                using var image = Image.FromStream(inStream);
                using var outStream = new MemoryStream();
                image.Save(outStream, ImageFormat.Png);
                return outStream.ToArray();
            }
            catch
            {
                return null;
            }
        }

        private sealed class ComponentVersionSnapshot
        {
            public int ComponentId { get; set; }
            public string PartNumber { get; set; } = string.Empty;
            public int? VersionId { get; set; }
            public int? VersionNumber { get; set; }
            public string? Name { get; set; }
            public AGR_ComponentType_e? ComponentType { get; set; }
            public int? AvaArticleArticle { get; set; }
            public DateTime? VersionUpdatedAt { get; set; }
        }

        private sealed class FileSnapshot
        {
            public int Id { get; set; }
            public int ComponentVersionId { get; set; }
            public AGR_FileType_e FileType { get; set; }
            public string? Hash { get; set; }
            public DateTime? LastModified { get; set; }
        }

        private sealed class PlacementSnapshot
        {
            public int ComponentFileId { get; set; }
            public AGR_PlacementTarget_e Target { get; set; }
            public AGR_PlacementState_e State { get; set; }
            public string? Hash { get; set; }
            public int ComponentId { get; set; }
            public int ComponentVersionId { get; set; }
            public int VersionNumber { get; set; }
            public AGR_FileType_e FileType { get; set; }
            public DateTime? FileLastModified { get; set; }
        }

        private sealed class GeoFileSnapshot
        {
            public int ComponentId { get; set; }
            public int ComponentVersionId { get; set; }
            public int VersionNumber { get; set; }
            public DateTime? LastModified { get; set; }
        }

        private sealed class MachineGeoFileSnapshot
        {
            public int? ComponentId { get; set; }
            public string? PartNumber { get; set; }
            public int? ComponentVersionId { get; set; }
            public int? VersionNumber { get; set; }
            public DateTime? LastWriteTime { get; set; }
            public DateTime LastSeenAt { get; set; }
        }

        private sealed class ProductionFileStatus
        {
            public StatusCell_e State { get; set; }
            public DateTime? SavedAt { get; set; }
            public int? VersionNumber { get; set; }
        }
        #endregion
    }

    public class ComponentStatusResult
    {
        public List<ComponentStatusRow> Rows { get; set; } = new();
        public int TotalCount { get; set; }
        public int AttentionCount { get; set; }
        public bool MachineGeoIndexReady { get; set; }
        public bool MachineGeoIndexRefreshing { get; set; }
        public DateTime? MachineGeoIndexUpdatedAt { get; set; }
        public string? MachineGeoIndexError { get; set; }
    }
}
