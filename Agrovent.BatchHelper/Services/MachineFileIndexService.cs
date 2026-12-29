using Agrovent.BatchHelper.Jobs;
using Agrovent.DAL;
using AgroventInfrastructure.Entities.Components;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agrovent.BatchHelper.Services
{
    /// <summary>
    /// Зеркало GEO/DXF: события watcher -> Jobs -> хеш + ComponentFile + ArtifactPlacement.
    /// Ручной файл связывается с последней листовой версией при однозначном PartNumber.
    /// </summary>
    public sealed class MachineFileIndexService
    {
        private const int WatcherJobPriority = 110;
        // Ночная сверка идёт после заданий AVA с приоритетом 150.
        private const int FullScanJobPriority = 160;
        private const string NightlyFullScanPayload = "{\"reason\":\"nightly\"}";

        private static readonly JsonSerializerOptions PayloadJsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly DataContext _context;
        private readonly PlacementService _placements;
        private readonly ILogger<MachineFileIndexService> _logger;

        #region CTOR
        public MachineFileIndexService(DataContext context, PlacementService placements,
            ILogger<MachineFileIndexService> logger)
        {
            _context = context;
            _placements = placements;
            _logger = logger;
        }
        #endregion

        #region METHODS
        /// <summary>Записать событие watcher и не дублировать задание того же типа для того же пути.</summary>
        public async Task<long> EnqueueEventAsync(string path, AGR_MachineFileEventType_e eventType,
            string? oldPath, CancellationToken ct)
        {
            var normalizedPath = NormalizePath(path);
            var normalizedOldPath = string.IsNullOrWhiteSpace(oldPath) ? null : NormalizePath(oldPath);
            var pathKey = PathKey(normalizedPath);
            var pathHash = PathHash(normalizedPath);
            var now = DateTime.UtcNow;

            var mirror = await GetOrCreateMirrorAsync(normalizedPath, ct);
            mirror.IsPresent = eventType != AGR_MachineFileEventType_e.Deleted;
            mirror.LastEventType = eventType;
            mirror.LastEventAt = now;
            mirror.UpdatedAt = now;

            var fileEvent = new MachineFileEvent
            {
                MachineFile = mirror,
                EventType = eventType,
                Path = normalizedPath,
                OldPath = normalizedOldPath,
                ObservedAt = now
            };
            _context.MachineFileEvents.Add(fileEvent);

            // Payload — jsonb: строковый Contains заставляет PostgreSQL разбирать
            // обычные значения поиска как JSON (ошибка 22P02). Дедупликация идёт
            // по обычным колонкам журнала событий и статусу связанного задания.
            var existingJobId = await _context.MachineFileEvents
                .Where(e => e.EventType == eventType
                            && e.MachineFile != null && e.MachineFile.PathKey == pathKey
                            && e.JobId != null && e.Job != null
                            && e.Job.Type == AGR_JobType_e.IndexMachineFile
                            && (e.Job.Status == AGR_JobStatus_e.Pending
                                || e.Job.Status == AGR_JobStatus_e.Running))
                .OrderByDescending(e => e.ObservedAt)
                .Select(e => e.JobId)
                .FirstOrDefaultAsync(ct);
            if (existingJobId.HasValue)
            {
                fileEvent.JobId = existingJobId.Value;
                await _context.SaveChangesAsync(ct);
                return existingJobId.Value;
            }

            // Сначала получаем Id события — задание закроет именно его, без дублирования журнала.
            await _context.SaveChangesAsync(ct);
            var job = new Job
            {
                Type = AGR_JobType_e.IndexMachineFile,
                Status = AGR_JobStatus_e.Pending,
                Priority = WatcherJobPriority,
                Payload = SerializePayload(new MachineFilePayload
                {
                    Path = normalizedPath,
                    PathHash = pathHash,
                    OldPath = normalizedOldPath,
                    EventType = eventType,
                    EventId = fileEvent.Id
                })
            };
            _context.Jobs.Add(job);
            fileEvent.Job = job;
            await _context.SaveChangesAsync(ct);
            return job.Id;
        }

        /// <summary>
        /// Поставить полную сверку папки, если такая сверка ещё не стоит в очереди.
        /// Для ночного запуска дополнительно гарантируется не более одного задания за локальные сутки,
        /// включая перезапуск BatchHelper в пределах часа сверки.
        /// </summary>
        public async Task<long> EnqueueFullScanAsync(CancellationToken ct, bool nightly = false)
        {
            if (nightly)
            {
                var localDate = DateTime.Now.Date;
                var dayStartUtc = localDate.ToUniversalTime();
                var dayEndUtc = localDate.AddDays(1).ToUniversalTime();
                var alreadyScheduled = await _context.Jobs
                    .Where(j => j.Type == AGR_JobType_e.SyncMachineFiles
                                && j.Payload == NightlyFullScanPayload
                                && j.CreatedAt >= dayStartUtc && j.CreatedAt < dayEndUtc)
                    .OrderByDescending(j => j.CreatedAt)
                    .FirstOrDefaultAsync(ct);
                if (alreadyScheduled != null)
                    return alreadyScheduled.Id;
            }

            var existing = await _context.Jobs
                .Where(j => j.Type == AGR_JobType_e.SyncMachineFiles
                            && (j.Status == AGR_JobStatus_e.Pending || j.Status == AGR_JobStatus_e.Running))
                .OrderByDescending(j => j.CreatedAt)
                .FirstOrDefaultAsync(ct);
            if (existing != null)
                return existing.Id;

            var job = new Job
            {
                Type = AGR_JobType_e.SyncMachineFiles,
                Status = AGR_JobStatus_e.Pending,
                Priority = FullScanJobPriority,
                Payload = nightly ? NightlyFullScanPayload : null
            };
            _context.Jobs.Add(job);
            await _context.SaveChangesAsync(ct);
            return job.Id;
        }

        /// <summary>Выполнить задание IndexMachineFile.</summary>
        public async Task IndexAsync(Job job, CancellationToken ct)
        {
            var payload = ParsePayload(job.Payload);
            try
            {
                await IndexFileAsync(payload.Path, payload.EventType, payload.OldPath,
                    job.Id, payload.EventId, null, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await TryMarkErrorAsync(payload, ex.Message);
                throw;
            }
        }

        /// <summary>Зарегистрировать файл собственного WriteGeo с версией из исходного задания.</summary>
        public Task IndexExportedFileAsync(string path, int componentVersionId, long? jobId, CancellationToken ct)
            => IndexFileAsync(path, AGR_MachineFileEventType_e.Discovered, null,
                jobId, null, componentVersionId, ct);

        /// <summary>Полная сверка верхнего уровня папки станка с зеркалом.</summary>
        public async Task<MachineFileSyncResult> ReconcileAsync(string root, long? jobId, CancellationToken ct)
        {
            if (!Directory.Exists(root))
                throw new IOException($"Папка станка недоступна: {root}");

            var paths = Directory.EnumerateFiles(root, "*.*", SearchOption.TopDirectoryOnly)
                .Where(IsSupportedFile)
                .Select(NormalizePath)
                .ToList();
            var diskKeys = paths.Select(PathKey).ToHashSet(StringComparer.Ordinal);
            var previouslyPresent = await _context.MachineFiles
                .Where(f => f.IsPresent)
                .ToListAsync(ct);

            var indexed = 0;
            var unchanged = 0;
            foreach (var path in paths)
            {
                ct.ThrowIfCancellationRequested();
                var key = PathKey(path);
                var mirror = await _context.MachineFiles.FirstOrDefaultAsync(f => f.PathKey == key, ct);
                var info = new FileInfo(path);
                if (mirror != null && mirror.IsPresent && !string.IsNullOrWhiteSpace(mirror.Hash)
                    && mirror.LastWriteTime == info.LastWriteTimeUtc && mirror.FileSize == info.Length)
                {
                    mirror.LastSeenAt = DateTime.UtcNow;
                    mirror.LastError = null;
                    unchanged++;
                    continue;
                }

                await IndexFileAsync(path, AGR_MachineFileEventType_e.Discovered,
                    null, jobId, null, null, ct);
                indexed++;
            }

            var missing = 0;
            foreach (var mirror in previouslyPresent.Where(f => !diskKeys.Contains(f.PathKey)))
            {
                ct.ThrowIfCancellationRequested();
                await MarkMissingCoreAsync(mirror.Path, AGR_MachineFileEventType_e.Deleted, jobId, ct);
                await FinalizeEventAsync(mirror, mirror.Path, AGR_MachineFileEventType_e.Deleted,
                    null, jobId, null, ct);
                await _context.SaveChangesAsync(ct);
                missing++;
            }

            await _context.SaveChangesAsync(ct);
            _logger.LogInformation(
                "Сверка GEO/DXF завершена: на диске {Scanned}, обновлено {Indexed}, без изменений {Unchanged}, пропало {Missing}",
                paths.Count, indexed, unchanged, missing);
            return new MachineFileSyncResult(paths.Count, indexed, missing, unchanged);
        }

        /// <summary>
        /// Обновить один файл. Для watcher componentVersionId=null — выбирается последняя листовая версия;
        /// для WriteGeo версия передаётся явно и не подменяется более новой.
        /// </summary>
        private async Task IndexFileAsync(string path, AGR_MachineFileEventType_e eventType,
            string? oldPath, long? jobId, long? eventId, int? componentVersionId, CancellationToken ct)
        {
            var normalizedPath = NormalizePath(path);
            if (!IsSupportedFile(normalizedPath))
                throw new FatalJobException($"IndexMachineFile: поддерживаются только GEO/DXF: {normalizedPath}");

            if (eventType == AGR_MachineFileEventType_e.Renamed && !string.IsNullOrWhiteSpace(oldPath))
                await MarkMissingCoreAsync(oldPath, AGR_MachineFileEventType_e.Renamed, jobId, ct);

            if (eventType == AGR_MachineFileEventType_e.Deleted)
            {
                var missingMirror = await MarkMissingCoreAsync(normalizedPath, eventType, jobId, ct);
                await FinalizeEventAsync(missingMirror, normalizedPath, eventType, oldPath, jobId, eventId, ct);
                await _context.SaveChangesAsync(ct);
                return;
            }

            if (!File.Exists(normalizedPath))
            {
                var missingMirror = await MarkMissingCoreAsync(normalizedPath, AGR_MachineFileEventType_e.Deleted, jobId, ct);
                await FinalizeEventAsync(missingMirror, normalizedPath, AGR_MachineFileEventType_e.Deleted,
                    oldPath, jobId, eventId, ct);
                await _context.SaveChangesAsync(ct);
                return;
            }

            var info = await WaitForStableFileAsync(normalizedPath, ct)
                ?? throw new IOException($"Файл исчез до вычисления хеша: {normalizedPath}");
            var hash = await PlacementService.ComputeHashAsync(normalizedPath, ct);
            var now = DateTime.UtcNow;
            var mirror = await GetOrCreateMirrorAsync(normalizedPath, ct);

            mirror.IsPresent = true;
            mirror.FileCreatedAt = info.CreationTimeUtc;
            mirror.LastWriteTime = info.LastWriteTimeUtc;
            mirror.FileSize = info.Length;
            mirror.Hash = hash;
            mirror.LastSeenAt = now;
            mirror.LastEventType = eventType;
            mirror.LastEventAt = now;
            mirror.LastError = null;
            mirror.UpdatedAt = now;

            ComponentVersion? version = null;
            string? partNumber;
            if (componentVersionId.HasValue)
            {
                version = await _context.ComponentVersions
                    .Include(v => v.Component)
                    .FirstOrDefaultAsync(v => v.Id == componentVersionId.Value, ct)
                    ?? throw new FatalJobException($"ComponentVersion Id={componentVersionId} не найдена");
                partNumber = version.Component.PartNumber;
            }
            else
            {
                var match = await FindBestComponentAsync(Path.GetFileNameWithoutExtension(normalizedPath), ct);
                partNumber = match?.PartNumber;
                if (match?.LatestComponentType == AGR_ComponentType_e.SheetMetallPart && match.LatestVersionId != null)
                {
                    version = await _context.ComponentVersions
                        .Include(v => v.Component)
                        .FirstOrDefaultAsync(v => v.Id == match.LatestVersionId.Value, ct);
                }
            }

            mirror.PartNumber = partNumber;
            if (version == null)
            {
                mirror.ComponentId = null;
                mirror.ComponentVersionId = null;
                mirror.ComponentFileId = null;
            }
            else
            {
                var fileType = FileTypeFromPath(normalizedPath);
                var componentFile = await _context.ComponentFiles.FirstOrDefaultAsync(
                    f => f.ComponentVersionId == version.Id && f.FileType == fileType, ct);
                if (componentFile == null)
                {
                    componentFile = new ComponentFile
                    {
                        ComponentVersionId = version.Id,
                        FileType = fileType,
                        FilePath = normalizedPath
                    };
                    _context.ComponentFiles.Add(componentFile);
                }

                componentFile.FilePath = normalizedPath;
                componentFile.Hash = hash;
                componentFile.LastModified = info.LastWriteTimeUtc;
                componentFile.FileSize = info.Length;
                componentFile.UpdatedAt = now;
                await _context.SaveChangesAsync(ct); // Id нужен для Placement и зеркала.

                var placements = await _context.ArtifactPlacements
                    .Where(p => p.ComponentFileId == componentFile.Id && p.Target == AGR_PlacementTarget_e.Machine)
                    .ToListAsync(ct);
                var placement = placements.FirstOrDefault(p => PathKey(p.Path) == PathKey(normalizedPath));
                if (placement == null)
                {
                    placement = new ArtifactPlacement
                    {
                        ComponentFileId = componentFile.Id,
                        Target = AGR_PlacementTarget_e.Machine,
                        Path = normalizedPath
                    };
                    _context.ArtifactPlacements.Add(placement);
                }

                foreach (var other in placements.Where(p => !ReferenceEquals(p, placement)
                             && PathKey(p.Path) != PathKey(normalizedPath)
                             && p.State == AGR_PlacementState_e.Ok))
                {
                    other.State = AGR_PlacementState_e.Outdated;
                    other.UpdatedAt = now;
                }

                placement.Hash = hash;
                placement.State = AGR_PlacementState_e.Ok;
                placement.VerifiedAt = now;
                placement.UpdatedAt = now;

                mirror.ComponentId = version.ComponentId;
                mirror.ComponentVersionId = version.Id;
                mirror.ComponentFileId = componentFile.Id;
                await _context.SaveChangesAsync(ct);

                await _placements.MarkPreviousVersionsOutdatedAsync(
                    version.ComponentId, version.Version, AGR_PlacementTarget_e.Machine, ct);
            }

            await FinalizeEventAsync(mirror, normalizedPath, eventType, oldPath, jobId, eventId, ct);
            await _context.SaveChangesAsync(ct);

            _logger.LogInformation(
                "GEO/DXF проиндексирован: {Path}, хеш {Hash}, {Link}",
                normalizedPath, hash,
                version == null ? "без связи с версией" : $"{version.Component.PartNumber} v{version.Version}");
        }

        private async Task<MachineFile> MarkMissingCoreAsync(string path,
            AGR_MachineFileEventType_e eventType, long? jobId, CancellationToken ct)
        {
            var normalizedPath = NormalizePath(path);
            var key = PathKey(normalizedPath);
            var now = DateTime.UtcNow;
            var mirror = await GetOrCreateMirrorAsync(normalizedPath, ct);
            mirror.IsPresent = false;
            mirror.LastSeenAt = now;
            mirror.LastEventType = eventType;
            mirror.LastEventAt = now;
            mirror.LastError = null;
            mirror.UpdatedAt = now;

            var placements = await _context.ArtifactPlacements
                .Where(p => p.Target == AGR_PlacementTarget_e.Machine && p.Path.ToUpper() == key)
                .ToListAsync(ct);
            foreach (var placement in placements)
            {
                placement.State = AGR_PlacementState_e.Missing;
                placement.VerifiedAt = now;
                placement.UpdatedAt = now;
            }

            return mirror;
        }

        private async Task FinalizeEventAsync(MachineFile mirror, string path,
            AGR_MachineFileEventType_e eventType, string? oldPath, long? jobId, long? eventId, CancellationToken ct)
        {
            if (eventId.HasValue)
            {
                var existing = await _context.MachineFileEvents.FirstOrDefaultAsync(e => e.Id == eventId.Value, ct);
                if (existing != null)
                {
                    existing.MachineFileId = mirror.Id;
                    existing.JobId ??= jobId;
                    existing.Error = null;
                    return;
                }
            }

            _context.MachineFileEvents.Add(new MachineFileEvent
            {
                MachineFile = mirror,
                EventType = eventType,
                Path = path,
                OldPath = oldPath,
                ObservedAt = DateTime.UtcNow,
                JobId = jobId
            });
        }

        private async Task<MachineFile> GetOrCreateMirrorAsync(string normalizedPath, CancellationToken ct)
        {
            var key = PathKey(normalizedPath);
            var mirror = await _context.MachineFiles.FirstOrDefaultAsync(f => f.PathKey == key, ct);
            if (mirror != null)
                return mirror;

            mirror = new MachineFile
            {
                Path = normalizedPath,
                PathKey = key,
                FileName = Path.GetFileName(normalizedPath),
                Extension = Path.GetExtension(normalizedPath).ToLowerInvariant(),
                LastEventType = AGR_MachineFileEventType_e.Discovered,
                LastSeenAt = DateTime.UtcNow,
                LastEventAt = DateTime.UtcNow
            };
            _context.MachineFiles.Add(mirror);
            return mirror;
        }

        private async Task<ComponentMatch?> FindBestComponentAsync(string baseName, CancellationToken ct)
        {
            // Маска PartNumber.Наименование.geo. Выбираем самое длинное известное обозначение,
            // чтобы точки внутри PartNumber не приводили к связи с более коротким чужим префиксом.
            return await _context.Components
                .Where(c => baseName == c.PartNumber || baseName.StartsWith(c.PartNumber + "."))
                .OrderByDescending(c => c.PartNumber.Length)
                .ThenBy(c => c.Id)
                .Select(c => new ComponentMatch
                {
                    PartNumber = c.PartNumber,
                    LatestVersionId = c.Versions
                        .OrderByDescending(v => v.Version)
                        .Select(v => (int?)v.Id)
                        .FirstOrDefault(),
                    LatestComponentType = c.Versions
                        .OrderByDescending(v => v.Version)
                        .Select(v => (AGR_ComponentType_e?)v.ComponentType)
                        .FirstOrDefault()
                })
                .FirstOrDefaultAsync(ct);
        }

        private async Task TryMarkErrorAsync(MachineFilePayload payload, string error)
        {
            try
            {
                var key = PathKey(payload.Path);
                var mirror = await _context.MachineFiles.FirstOrDefaultAsync(f => f.PathKey == key);
                if (mirror != null)
                {
                    mirror.LastError = error;
                    mirror.UpdatedAt = DateTime.UtcNow;
                }
                if (payload.EventId.HasValue)
                {
                    var fileEvent = await _context.MachineFileEvents.FirstOrDefaultAsync(e => e.Id == payload.EventId.Value);
                    if (fileEvent != null)
                        fileEvent.Error = error;
                }
                await _context.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Не удалось записать ошибку индексации GEO/DXF в зеркало: {Path}", payload.Path);
            }
        }

        private static async Task<FileInfo?> WaitForStableFileAsync(string path, CancellationToken ct)
        {
            long previousLength = -1;
            DateTime previousWrite = DateTime.MinValue;
            for (var attempt = 0; attempt < 7; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var info = new FileInfo(path);
                if (!info.Exists)
                    return null;

                if (info.Length == previousLength && info.LastWriteTimeUtc == previousWrite)
                    return info;

                previousLength = info.Length;
                previousWrite = info.LastWriteTimeUtc;
                await Task.Delay(300, ct);
            }

            throw new IOException($"Файл продолжает изменяться, хеш не вычислен: {path}");
        }

        private static bool IsSupportedFile(string path)
        {
            var extension = Path.GetExtension(path);
            return extension.Equals(".geo", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".dxf", StringComparison.OrdinalIgnoreCase);
        }

        private static AGR_FileType_e FileTypeFromPath(string path)
            => Path.GetExtension(path).Equals(".geo", StringComparison.OrdinalIgnoreCase)
                ? AGR_FileType_e.MachineGeo
                : AGR_FileType_e.MachineDxf;

        private static string NormalizePath(string path)
            => Path.GetFullPath(path);

        private static string PathKey(string path)
            => NormalizePath(path).ToUpperInvariant();

        private static string PathHash(string normalizedPath)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(PathKey(normalizedPath)));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        private static string SerializePayload(MachineFilePayload payload)
            => JsonSerializer.Serialize(payload, PayloadJsonOptions);

        private static MachineFilePayload ParsePayload(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new FatalJobException("IndexMachineFile: пустой Payload");
            var payload = JsonSerializer.Deserialize<MachineFilePayload>(json, PayloadJsonOptions);
            if (payload == null || string.IsNullOrWhiteSpace(payload.Path))
                throw new FatalJobException("IndexMachineFile: в Payload не указан path");
            return payload;
        }

        private sealed class MachineFilePayload
        {
            public string Path { get; set; } = string.Empty;
            public string PathHash { get; set; } = string.Empty;
            public string? OldPath { get; set; }
            public AGR_MachineFileEventType_e EventType { get; set; }
            public long? EventId { get; set; }
        }

        private sealed class ComponentMatch
        {
            public string PartNumber { get; set; } = string.Empty;
            public int? LatestVersionId { get; set; }
            public AGR_ComponentType_e? LatestComponentType { get; set; }
        }
        #endregion
    }

    public sealed record MachineFileSyncResult(int Scanned, int Indexed, int Missing, int Unchanged);
}
