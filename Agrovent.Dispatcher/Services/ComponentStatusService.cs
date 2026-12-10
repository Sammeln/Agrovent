using Agrovent.DAL;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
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

        /// <summary>Есть ReleaseRecord ExportToProduction на последнюю версию (версия выпущена в производство).</summary>
        public bool ReleasedToProduction { get; set; }

        public StatusCell_e StorageModel { get; set; }
        public StatusCell_e StorageDrawing { get; set; }
        public StatusCell_e ProductionModel { get; set; }
        public StatusCell_e ProductionDrawing { get; set; }
        public StatusCell_e Machine { get; set; }

        /// <summary>
        /// Фильтр «требуют внимания»: сломанное/устаревшее размещение, очередь разбора артикулов
        /// или выпущенная в производство версия без размещения (NotPlaced без выпуска — не сигнал:
        /// компонент могут ещё только готовить).
        /// </summary>
        public bool NeedsAttention =>
            InMatchQueue
            || ProductionModel is StatusCell_e.Outdated or StatusCell_e.Missing
            || ProductionDrawing is StatusCell_e.Outdated or StatusCell_e.Missing
            || Machine is StatusCell_e.Outdated or StatusCell_e.Missing
            || (ReleasedToProduction
                && (ProductionModel == StatusCell_e.NotPlaced || ProductionDrawing == StatusCell_e.NotPlaced));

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
        private readonly MachineGeoIndexService _machineGeoIndex;

        #region CTOR
        public ComponentStatusService(IDbContextFactory<DataContext> factory,
            MachineGeoIndexService machineGeoIndex)
        {
            _factory = factory;
            _machineGeoIndex = machineGeoIndex;
        }
        #endregion

        #region METHODS
        /// <summary>
        /// Строки таблицы компонентов. Фильтр «требуют внимания» — вычисляемый,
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

            var versionIds = latest.Where(x => x.Latest != null).Select(x => x.Latest!.Id).ToList();
            var componentIds = latest.Select(x => x.Id).ToList();

            // Файлы хранилища последних версий.
            var files = await db.ComponentFiles
                .Where(f => versionIds.Contains(f.ComponentVersionId))
                .Select(f => new { f.Id, f.ComponentVersionId, f.FileType })
                .ToListAsync(ct);

            // Размещения этих файлов.
            var fileIds = files.Select(f => f.Id).ToList();
            var placements = await db.ArtifactPlacements
                .Where(p => fileIds.Contains(p.ComponentFileId))
                .Select(p => new { p.ComponentFileId, p.Target, p.State })
                .ToListAsync(ct);

            // Компоненты в очереди ручного разбора артикулов.
            var queuedComponentIds = (await db.ArticleMatchQueue
                .Where(q => q.Status == AGR_MatchQueueStatus_e.Pending && componentIds.Contains(q.ComponentId))
                .Select(q => q.ComponentId)
                .ToListAsync(ct))
                .ToHashSet();

            // Версии, выпущенные в производство (ReleaseRecords ExportToProduction, этап 2.5).
            var releasedVersionIds = (await db.ReleaseRecords
                .Where(r => r.Action == AGR_ReleaseAction_e.ExportToProduction
                            && r.ComponentVersionId != 0
                            && versionIds.Contains(r.ComponentVersionId))
                .Select(r => r.ComponentVersionId)
                .ToListAsync(ct))
                .ToHashSet();

            // GEO прежних версий: после появления новой версии это сигнал «устарел»,
            // даже если старый файл всё ещё лежит в папке станка под тем же обозначением.
            var componentsWithPreviousGeo = (await db.ComponentFiles
                .Where(f => f.FileType == AGR_FileType_e.MachineGeo
                            && componentIds.Contains(f.ComponentVersion.ComponentId)
                            && !versionIds.Contains(f.ComponentVersionId))
                .Select(f => f.ComponentVersion.ComponentId)
                .ToListAsync(ct))
                .ToHashSet();

            var rows = new List<ComponentStatusRow>(latest.Count);
            foreach (var x in latest)
            {
                var row = new ComponentStatusRow
                {
                    ComponentId = x.Id,
                    PartNumber = x.PartNumber,
                    LatestVersionId = x.Latest?.Id,
                    LatestVersionNumber = x.Latest?.Version,
                    Name = x.Latest?.Name,
                    ComponentType = x.Latest?.ComponentType,
                    VersionUpdatedAt = x.Latest != null ? x.Latest.UpdatedAt ?? x.Latest.CreatedAt : null,
                    HasArticle = x.Latest?.AvaArticleArticle != null,
                    Article = x.Latest?.AvaArticleArticle,
                    InMatchQueue = queuedComponentIds.Contains(x.Id),
                    ReleasedToProduction = x.Latest != null && releasedVersionIds.Contains(x.Latest.Id)
                };

                if (x.Latest != null)
                {
                    var versionFiles = files.Where(f => f.ComponentVersionId == x.Latest.Id).ToList();
                    var modelFile = versionFiles.FirstOrDefault(f => f.FileType == AGR_FileType_e.StorageModel);
                    var drawingFile = versionFiles.FirstOrDefault(f => f.FileType == AGR_FileType_e.StorageDrawing);
                    var geoFile = versionFiles.FirstOrDefault(f => f.FileType == AGR_FileType_e.MachineGeo);

                    row.StorageModel = modelFile != null ? StatusCell_e.Ok : StatusCell_e.None;
                    row.StorageDrawing = drawingFile != null ? StatusCell_e.Ok : StatusCell_e.None;
                    row.ProductionModel = PlacementCell(modelFile?.Id, AGR_PlacementTarget_e.Production);
                    row.ProductionDrawing = PlacementCell(drawingFile?.Id, AGR_PlacementTarget_e.Production);
                    row.Machine = PlacementCell(geoFile?.Id, AGR_PlacementTarget_e.Machine);
                }

                rows.Add(row);
            }

            // Сетевого сканирования здесь больше нет: используем последний фоновый снимок.
            // Приоритет у версионных данных БД: GEO прежней версии всегда Outdated, а не Present.
            var geoSnapshot = _machineGeoIndex.Snapshot;
            foreach (var row in rows.Where(r => r.Machine == StatusCell_e.None))
            {
                if (componentsWithPreviousGeo.Contains(row.ComponentId))
                    row.Machine = StatusCell_e.Outdated;
                else if (geoSnapshot.IsReady && geoSnapshot.PartNumbers.Contains(row.PartNumber))
                    row.Machine = StatusCell_e.Present;
            }

            // Фильтр внимания применяем после выставления Outdated по прежней версии.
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
                MachineGeoIndexReady = geoSnapshot.IsReady,
                MachineGeoIndexRefreshing = _machineGeoIndex.IsRefreshing,
                MachineGeoIndexUpdatedAt = geoSnapshot.UpdatedAt,
                MachineGeoIndexError = geoSnapshot.Error
            };

            // Локальные функции: статус размещения файла в целевой папке.
            StatusCell_e PlacementCell(int? fileId, AGR_PlacementTarget_e target)
            {
                if (fileId == null)
                    return StatusCell_e.None;
                var placement = placements
                    .Where(p => p.ComponentFileId == fileId.Value && p.Target == target)
                    // Если размещений несколько — показываем худшее.
                    .OrderByDescending(p => p.State == AGR_PlacementState_e.Missing)
                    .ThenByDescending(p => p.State == AGR_PlacementState_e.Outdated)
                    .FirstOrDefault();
                if (placement == null)
                    return target == AGR_PlacementTarget_e.Production ? StatusCell_e.NotPlaced : StatusCell_e.None;
                return placement.State switch
                {
                    AGR_PlacementState_e.Ok => StatusCell_e.Ok,
                    AGR_PlacementState_e.Outdated => StatusCell_e.Outdated,
                    AGR_PlacementState_e.Missing => StatusCell_e.Missing,
                    _ => StatusCell_e.None
                };
            }

        }

        /// <summary>
        /// BMP-байты превью из SW -> PNG. При любой проблеме (битые данные, экзотический формат)
        /// возвращает null: превью — декоративная функция, строка таблицы не должна падать.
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
