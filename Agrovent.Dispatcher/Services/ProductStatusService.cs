using Agrovent.DAL;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;
using System.Drawing;
using System.Drawing.Imaging;

namespace Agrovent.Dispatcher.Services
{
    public enum ProductOverallStatus_e
    {
        Ok,
        MissingPdm,
        Warning,
        Error
    }

    /// <summary>Карточка последней корневой сборки и агрегированные состояния её точного состава.</summary>
    public class ProductStatusRow
    {
        public int ComponentId { get; set; }
        public string PartNumber { get; set; } = string.Empty;
        public int LatestVersionId { get; set; }
        public int LatestVersionNumber { get; set; }
        public string? Name { get; set; }
        public DateTime VersionUpdatedAt { get; set; }
        public byte[]? PreviewPng { get; set; }

        public int ComponentCount { get; set; }
        public int SheetPartCount { get; set; }
        public int ErrorComponents { get; set; }
        public int WarningComponents { get; set; }
        public int MissingPdmComponents { get; set; }
        public List<string> ErrorDetails { get; set; } = new();
        public List<string> WarningDetails { get; set; } = new();
        public ProductOverallStatus_e OverallStatus { get; set; }

        public bool NeedsAttention => OverallStatus != ProductOverallStatus_e.Ok;
        public List<int> CopyVersionIds { get; set; } = new();
        public List<int> GeoVersionIds { get; set; } = new();
        public bool CanCopy => CopyVersionIds.Count > 0;
        public bool CanGenerateGeo => GeoVersionIds.Count > 0;
        public bool CanSelect => CanCopy || CanGenerateGeo;
    }

    public class ProductStatusResult
    {
        public List<ProductStatusRow> Rows { get; set; } = new();
        public int TotalCount { get; set; }
        public int AttentionCount { get; set; }
    }

    public class ProductCompositionInfo
    {
        public int ComponentId { get; set; }
        public string PartNumber { get; set; } = string.Empty;
        public string? Name { get; set; }
        public int LatestVersionNumber { get; set; }
        public DateTime VersionUpdatedAt { get; set; }
        public List<int> VersionIds { get; set; } = new();
    }

    /// <summary>
    /// Изделия: последние версии корневых сборок. Состав, статусы и команды используют
    /// только версии из AssemblyStructures, а не последние версии дочерних PartNumber.
    /// </summary>
    public class ProductStatusService
    {
        private readonly IDbContextFactory<DataContext> _factory;

        #region CTOR
        public ProductStatusService(IDbContextFactory<DataContext> factory)
        {
            _factory = factory;
        }
        #endregion

        #region METHODS
        public async Task<ProductStatusResult> GetRowsAsync(string? search, bool needsAttentionOnly,
            int take, CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);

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
                            v.UpdatedAt,
                            v.CreatedAt
                        })
                        .FirstOrDefault()
                });

            // Одна карточка на последнюю корневую сборку: у версии есть собственный состав,
            // и эта последняя версия не является дочерней в другой сохранённой структуре.
            latestQuery = latestQuery.Where(x => x.Latest != null
                && x.Latest.ComponentType == AGR_ComponentType_e.Assembly
                && db.AssemblyStructures.Any(s => s.ParentComponentVersionId == x.Latest.Id)
                && !db.AssemblyStructures.Any(s => s.ChildComponentVersionId == x.Latest.Id));

            if (!string.IsNullOrWhiteSpace(search))
            {
                var pattern = $"%{search.Trim()}%";
                latestQuery = latestQuery.Where(x =>
                    EF.Functions.ILike(x.PartNumber, pattern)
                    || (x.Latest != null && EF.Functions.ILike(x.Latest.Name, pattern)));
            }

            var roots = await latestQuery
                .OrderByDescending(x => x.Latest != null ? (DateTime?)(x.Latest.UpdatedAt ?? x.Latest.CreatedAt) : null)
                .ToListAsync(ct);
            if (roots.Count == 0)
                return new ProductStatusResult();

            // Вся структура читается одним запросом; дальше обход выполняется в памяти.
            var structures = await db.AssemblyStructures
                .AsNoTracking()
                .Select(s => new StructureLink
                {
                    ParentVersionId = s.ParentComponentVersionId,
                    ChildVersionId = s.ChildComponentVersionId
                })
                .ToListAsync(ct);
            var childrenByParent = structures
                .GroupBy(s => s.ParentVersionId)
                .ToDictionary(g => g.Key, g => g.Select(s => s.ChildVersionId).ToList());

            var relevantVersionIds = structures
                .SelectMany(s => new[] { s.ParentVersionId, s.ChildVersionId })
                .Concat(roots.Select(r => r.Latest!.Id))
                .Distinct()
                .ToList();
            var versionInfoById = await db.ComponentVersions
                .AsNoTracking()
                .Where(v => relevantVersionIds.Contains(v.Id))
                .Select(v => new VersionInfo
                {
                    Id = v.Id,
                    ComponentId = v.ComponentId,
                    PartNumber = v.Component.PartNumber,
                    Name = v.Name,
                    Version = v.Version,
                    ComponentType = v.ComponentType
                })
                .ToDictionaryAsync(v => v.Id, ct);

            // Для одного PartNumber внутри изделия выбираем старшую из версий, реально
            // встречающихся в его структуре. Внешние более новые версии не подставляются.
            var compositions = new Dictionary<int, List<VersionInfo>>();
            foreach (var root in roots)
            {
                var pending = new Stack<int>();
                var visited = new HashSet<int>();
                var collected = new List<VersionInfo>();
                pending.Push(root.Latest!.Id);

                while (pending.Count > 0)
                {
                    var versionId = pending.Pop();
                    if (!visited.Add(versionId))
                        continue;
                    if (versionInfoById.TryGetValue(versionId, out var info))
                        collected.Add(info);
                    if (!childrenByParent.TryGetValue(versionId, out var children))
                        continue;
                    foreach (var childId in children)
                        pending.Push(childId);
                }

                compositions[root.Id] = collected
                    .GroupBy(v => v.ComponentId)
                    .Select(g => g.OrderByDescending(v => v.Version).First())
                    .Where(v => v.ComponentType != AGR_ComponentType_e.Purchased
                                && v.ComponentType != AGR_ComponentType_e.NA)
                    .ToList();
            }

            var compositionVersions = compositions.Values.SelectMany(v => v).ToList();
            var versionIds = compositionVersions.Select(v => v.Id).Distinct().ToList();
            var componentIds = compositionVersions.Select(v => v.ComponentId).Distinct().ToList();
            var partNumbers = compositionVersions.Select(v => v.PartNumber).Distinct().ToList();

            var files = await db.ComponentFiles
                .AsNoTracking()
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

            var currentPlacements = await db.ArtifactPlacements
                .AsNoTracking()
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
                    FileType = p.ComponentFile.FileType
                })
                .ToListAsync(ct);

            // Прежние копии PROD нужны, чтобы отличить устаревший файл от отсутствия размещения.
            var previousProductionPlacements = await db.ArtifactPlacements
                .AsNoTracking()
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
                    FileType = p.ComponentFile.FileType
                })
                .ToListAsync(ct);
            var productionPlacements = currentPlacements
                .Where(p => p.Target == AGR_PlacementTarget_e.Production)
                .Concat(previousProductionPlacements)
                .ToList();

            var queuedComponentIds = (await db.ArticleMatchQueue
                .AsNoTracking()
                .Where(q => q.Status == AGR_MatchQueueStatus_e.Pending && componentIds.Contains(q.ComponentId))
                .Select(q => q.ComponentId)
                .ToListAsync(ct))
                .ToHashSet();

            var previousGeoByComponent = (await db.ComponentFiles
                .AsNoTracking()
                .Where(f => f.FileType == AGR_FileType_e.MachineGeo
                            && componentIds.Contains(f.ComponentVersion.ComponentId)
                            && !versionIds.Contains(f.ComponentVersionId))
                .Select(f => new GeoFileSnapshot
                {
                    ComponentId = f.ComponentVersion.ComponentId,
                    VersionNumber = f.ComponentVersion.Version
                })
                .ToListAsync(ct))
                .GroupBy(f => f.ComponentId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.VersionNumber).First());

            var machineGeoFiles = await db.MachineFiles
                .AsNoTracking()
                .Where(f => f.IsPresent && f.Extension == ".geo"
                            && ((f.ComponentId != null && componentIds.Contains(f.ComponentId.Value))
                                || (f.PartNumber != null && partNumbers.Contains(f.PartNumber))))
                .Select(f => new MachineGeoFileSnapshot
                {
                    ComponentId = f.ComponentId,
                    PartNumber = f.PartNumber,
                    ComponentVersionId = f.ComponentVersionId,
                    LastWriteTime = f.LastWriteTime,
                    LastSeenAt = f.LastSeenAt
                })
                .ToListAsync(ct);

            var rows = new List<ProductStatusRow>(roots.Count);
            foreach (var root in roots)
            {
                var composition = compositions[root.Id];
                var row = new ProductStatusRow
                {
                    ComponentId = root.Id,
                    PartNumber = root.PartNumber,
                    LatestVersionId = root.Latest!.Id,
                    LatestVersionNumber = root.Latest.Version,
                    Name = root.Latest.Name,
                    VersionUpdatedAt = root.Latest.UpdatedAt ?? root.Latest.CreatedAt,
                    ComponentCount = composition.Count,
                    SheetPartCount = composition.Count(v => v.ComponentType == AGR_ComponentType_e.SheetMetallPart)
                };

                foreach (var version in composition)
                {
                    var evaluation = Evaluate(version, files, currentPlacements, productionPlacements,
                        queuedComponentIds, previousGeoByComponent, machineGeoFiles);
                    if (evaluation.HasError)
                        row.ErrorComponents++;
                    if (evaluation.HasWarning)
                        row.WarningComponents++;
                    if (evaluation.MissingPdm)
                        row.MissingPdmComponents++;
                    row.ErrorDetails.AddRange(evaluation.ErrorDetails);
                    row.WarningDetails.AddRange(evaluation.WarningDetails);
                    if (evaluation.CanCopy)
                        row.CopyVersionIds.Add(version.Id);
                    if (evaluation.CanGenerateGeo)
                        row.GeoVersionIds.Add(version.Id);
                }

                row.OverallStatus = row.ErrorComponents > 0 ? ProductOverallStatus_e.Error
                    : row.WarningComponents > 0 ? ProductOverallStatus_e.Warning
                    : row.MissingPdmComponents > 0 ? ProductOverallStatus_e.MissingPdm
                    : ProductOverallStatus_e.Ok;
                rows.Add(row);
            }

            var filtered = needsAttentionOnly ? rows.Where(r => r.NeedsAttention).ToList() : rows;
            var page = filtered.Take(take).ToList();

            var pageVersionIds = page.Select(r => r.LatestVersionId).ToList();
            if (pageVersionIds.Count > 0)
            {
                var previews = await db.ComponentVersions
                    .AsNoTracking()
                    .Where(v => pageVersionIds.Contains(v.Id) && v.PreviewImage != null)
                    .Select(v => new { v.Id, v.PreviewImage })
                    .ToListAsync(ct);
                var previewByVersion = previews.ToDictionary(x => x.Id, x => BmpToPng(x.PreviewImage!));
                foreach (var row in page)
                {
                    if (previewByVersion.TryGetValue(row.LatestVersionId, out var png))
                        row.PreviewPng = png;
                }
            }

            return new ProductStatusResult
            {
                Rows = page,
                TotalCount = filtered.Count,
                AttentionCount = rows.Count(r => r.NeedsAttention)
            };
        }

        /// <summary>Точный состав одного изделия для страницы подробных карточек.</summary>
        public async Task<ProductCompositionInfo?> GetCompositionAsync(int componentId,
            CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var root = await db.Components
                .AsNoTracking()
                .Where(c => c.Id == componentId)
                .Select(c => new
                {
                    c.Id,
                    c.PartNumber,
                    Latest = c.Versions
                        .OrderByDescending(v => v.Version)
                        .Select(v => new { v.Id, v.Version, v.Name, v.UpdatedAt, v.CreatedAt })
                        .FirstOrDefault()
                })
                .FirstOrDefaultAsync(ct);
            if (root?.Latest == null)
                return null;

            var rootVersionId = root.Latest.Id;
            var hasComposition = await db.AssemblyStructures
                .AnyAsync(s => s.ParentComponentVersionId == rootVersionId, ct);
            var isChild = await db.AssemblyStructures
                .AnyAsync(s => s.ChildComponentVersionId == rootVersionId, ct);
            if (!hasComposition || isChild)
                return null;

            var structures = await db.AssemblyStructures
                .AsNoTracking()
                .Select(s => new StructureLink
                {
                    ParentVersionId = s.ParentComponentVersionId,
                    ChildVersionId = s.ChildComponentVersionId
                })
                .ToListAsync(ct);
            var childrenByParent = structures
                .GroupBy(s => s.ParentVersionId)
                .ToDictionary(g => g.Key, g => g.Select(s => s.ChildVersionId).ToList());
            var relevantVersionIds = structures
                .SelectMany(s => new[] { s.ParentVersionId, s.ChildVersionId })
                .Append(rootVersionId)
                .Distinct()
                .ToList();
            var versionInfoById = await db.ComponentVersions
                .AsNoTracking()
                .Where(v => relevantVersionIds.Contains(v.Id))
                .Select(v => new VersionInfo
                {
                    Id = v.Id,
                    ComponentId = v.ComponentId,
                    PartNumber = v.Component.PartNumber,
                    Name = v.Name,
                    Version = v.Version,
                    ComponentType = v.ComponentType
                })
                .ToDictionaryAsync(v => v.Id, ct);

            var pending = new Stack<int>();
            var visited = new HashSet<int>();
            var collected = new List<VersionInfo>();
            pending.Push(rootVersionId);
            while (pending.Count > 0)
            {
                var versionId = pending.Pop();
                if (!visited.Add(versionId))
                    continue;
                if (versionInfoById.TryGetValue(versionId, out var info))
                    collected.Add(info);
                if (childrenByParent.TryGetValue(versionId, out var children))
                {
                    foreach (var childId in children)
                        pending.Push(childId);
                }
            }

            return new ProductCompositionInfo
            {
                ComponentId = root.Id,
                PartNumber = root.PartNumber,
                Name = root.Latest.Name,
                LatestVersionNumber = root.Latest.Version,
                VersionUpdatedAt = root.Latest.UpdatedAt ?? root.Latest.CreatedAt,
                VersionIds = collected
                    .GroupBy(v => v.ComponentId)
                    .Select(g => g.OrderByDescending(v => v.Version).First())
                    .Where(v => v.ComponentType != AGR_ComponentType_e.Purchased
                                && v.ComponentType != AGR_ComponentType_e.NA)
                    .Select(v => v.Id)
                    .ToList()
            };
        }

        private static ComponentEvaluation Evaluate(VersionInfo version,
            IReadOnlyCollection<FileSnapshot> allFiles,
            IReadOnlyCollection<PlacementSnapshot> currentPlacements,
            IReadOnlyCollection<PlacementSnapshot> productionPlacements,
            IReadOnlySet<int> queuedComponentIds,
            IReadOnlyDictionary<int, GeoFileSnapshot> previousGeoByComponent,
            IReadOnlyCollection<MachineGeoFileSnapshot> machineGeoFiles)
        {
            var versionFiles = allFiles.Where(f => f.ComponentVersionId == version.Id).ToList();
            var modelFile = versionFiles.FirstOrDefault(f => f.FileType == AGR_FileType_e.StorageModel);
            var drawingFile = versionFiles.FirstOrDefault(f => f.FileType == AGR_FileType_e.StorageDrawing);
            var geoFile = versionFiles.FirstOrDefault(f => f.FileType == AGR_FileType_e.MachineGeo);
            var componentPlacements = productionPlacements.Where(p => p.ComponentId == version.ComponentId).ToList();

            var productionModel = ResolveProduction(modelFile, version.Version, componentPlacements);
            var productionDrawing = ResolveProduction(drawingFile, version.Version, componentPlacements);
            var machine = StatusCell_e.None;

            if (version.ComponentType == AGR_ComponentType_e.SheetMetallPart)
            {
                machine = MachineCell(geoFile, currentPlacements);
                var mirrorGeo = machineGeoFiles
                    .Where(f => f.ComponentId == version.ComponentId
                        || (f.ComponentId == null
                            && string.Equals(f.PartNumber, version.PartNumber, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(f => f.LastWriteTime ?? f.LastSeenAt)
                    .FirstOrDefault();
                if (mirrorGeo != null)
                {
                    machine = mirrorGeo.ComponentId == version.ComponentId && mirrorGeo.ComponentVersionId != null
                        ? mirrorGeo.ComponentVersionId == version.Id ? StatusCell_e.Ok : StatusCell_e.Outdated
                        : StatusCell_e.Present;
                }
                else if (machine == StatusCell_e.None && previousGeoByComponent.ContainsKey(version.ComponentId))
                {
                    machine = StatusCell_e.Outdated;
                }
            }

            var inMatchQueue = queuedComponentIds.Contains(version.ComponentId);
            var errors = new List<string>();
            var warnings = new List<string>();
            if (productionModel == StatusCell_e.Outdated)
                errors.Add("3D-модель в PROD устарела");
            if (productionDrawing == StatusCell_e.Outdated)
                errors.Add("чертёж в PROD устарел");
            if (machine == StatusCell_e.Outdated)
                errors.Add("GEO устарел");
            if (productionModel == StatusCell_e.NotPlaced)
                warnings.Add("3D-модель не размещена в PROD");
            if (productionModel == StatusCell_e.Missing)
                warnings.Add("файл 3D-модели отсутствует в PROD");
            if (productionDrawing == StatusCell_e.NotPlaced)
                warnings.Add("чертёж не размещён в PROD");
            if (productionDrawing == StatusCell_e.Missing)
                warnings.Add("файл чертежа отсутствует в PROD");
            if (machine == StatusCell_e.Missing)
                warnings.Add("файл GEO отсутствует");
            if (inMatchQueue)
                warnings.Add("артикул ожидает ручного разбора");

            var caption = $"{version.PartNumber} — {version.Name} (v{version.Version})";
            return new ComponentEvaluation
            {
                MissingPdm = modelFile == null || drawingFile == null,
                HasError = errors.Count > 0,
                HasWarning = warnings.Count > 0,
                ErrorDetails = errors.Count > 0
                    ? new List<string> { $"{caption}: {string.Join("; ", errors)}" }
                    : new List<string>(),
                WarningDetails = warnings.Count > 0
                    ? new List<string> { $"{caption}: {string.Join("; ", warnings)}" }
                    : new List<string>(),
                CanCopy = modelFile != null || drawingFile != null,
                CanGenerateGeo = version.ComponentType == AGR_ComponentType_e.SheetMetallPart && modelFile != null
            };
        }

        private static StatusCell_e ResolveProduction(FileSnapshot? source, int currentVersion,
            IReadOnlyCollection<PlacementSnapshot> componentPlacements)
        {
            if (source == null)
                return StatusCell_e.None;

            var current = componentPlacements
                .Where(p => p.ComponentFileId == source.Id)
                .OrderByDescending(p => p.State == AGR_PlacementState_e.Missing)
                .ThenByDescending(p => p.State == AGR_PlacementState_e.Outdated)
                .FirstOrDefault();
            if (current != null)
                return ProductionCell(source, current);

            var previous = componentPlacements
                .Where(p => p.FileType == source.FileType && p.VersionNumber < currentVersion)
                .OrderByDescending(p => p.VersionNumber)
                .ThenByDescending(p => p.State == AGR_PlacementState_e.Missing)
                .ThenByDescending(p => p.State == AGR_PlacementState_e.Outdated)
                .FirstOrDefault();
            return previous != null ? ProductionCell(source, previous) : StatusCell_e.NotPlaced;
        }

        private static StatusCell_e ProductionCell(FileSnapshot source, PlacementSnapshot placement)
        {
            if (placement.State == AGR_PlacementState_e.Missing)
                return StatusCell_e.Missing;
            if (!string.IsNullOrWhiteSpace(source.Hash) && !string.IsNullOrWhiteSpace(placement.Hash))
            {
                return string.Equals(source.Hash, placement.Hash, StringComparison.OrdinalIgnoreCase)
                    ? StatusCell_e.Ok
                    : StatusCell_e.Outdated;
            }
            if (placement.ComponentVersionId != source.ComponentVersionId)
                return StatusCell_e.Outdated;
            return placement.State switch
            {
                AGR_PlacementState_e.Ok => StatusCell_e.Ok,
                AGR_PlacementState_e.Outdated => StatusCell_e.Outdated,
                _ => StatusCell_e.NotPlaced
            };
        }

        private static StatusCell_e MachineCell(FileSnapshot? geoFile,
            IReadOnlyCollection<PlacementSnapshot> placements)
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

        private sealed class StructureLink
        {
            public int ParentVersionId { get; set; }
            public int ChildVersionId { get; set; }
        }

        private sealed class VersionInfo
        {
            public int Id { get; set; }
            public int ComponentId { get; set; }
            public string PartNumber { get; set; } = string.Empty;
            public string? Name { get; set; }
            public int Version { get; set; }
            public AGR_ComponentType_e ComponentType { get; set; }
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
        }

        private sealed class GeoFileSnapshot
        {
            public int ComponentId { get; set; }
            public int VersionNumber { get; set; }
        }

        private sealed class MachineGeoFileSnapshot
        {
            public int? ComponentId { get; set; }
            public string? PartNumber { get; set; }
            public int? ComponentVersionId { get; set; }
            public DateTime? LastWriteTime { get; set; }
            public DateTime LastSeenAt { get; set; }
        }

        private sealed class ComponentEvaluation
        {
            public bool MissingPdm { get; set; }
            public bool HasError { get; set; }
            public bool HasWarning { get; set; }
            public List<string> ErrorDetails { get; set; } = new();
            public List<string> WarningDetails { get; set; } = new();
            public bool CanCopy { get; set; }
            public bool CanGenerateGeo { get; set; }
        }
        #endregion
    }
}
