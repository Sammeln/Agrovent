using System.Security.Cryptography;
using Agrovent.DAL;
using AgroventInfrastructure.Entities.Components;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;

namespace Agrovent.BatchHelper.Services
{
    /// <summary>
    /// Размещение артефактов в целевых папках (этап 2.4): копирование файла версии
    /// в папку производства/станочника, простановка хешей (ComponentFiles.Hash оригинала
    /// и ArtifactPlacements.Hash копии) и upsert строки размещения.
    /// Файлы в целевых папках не содержат версии в имени, поэтому перезапись выполняет
    /// только BatchHelper, а актуальность копии определяется хешем (документ 02, раздел 5).
    /// </summary>
    public class PlacementService
    {
        private readonly DataContext _context;
        private readonly ILogger<PlacementService> _logger;

        #region CTOR
        public PlacementService(DataContext context, ILogger<PlacementService> logger)
        {
            _context = context;
            _logger = logger;
        }
        #endregion

        #region METHODS
        /// <summary>SHA-256 файла, hex в нижнем регистре (потоково, без загрузки файла в память).</summary>
        public static async Task<string> ComputeHashAsync(string path, CancellationToken ct)
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 1024 * 1024, options: FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var sha256 = SHA256.Create();
            var hash = await sha256.ComputeHashAsync(stream, ct);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        /// <summary>
        /// Разместить файл в целевой папке: посчитать/обновить хеш оригинала,
        /// при расхождении хешей атомарно перезаписать копию (temp + move) и upsert-нуть
        /// строку ArtifactPlacements (State=Ok, Hash, VerifiedAt=now).
        /// Возвращает true, если копия была (пере)записана, false — копия уже актуальна.
        /// </summary>
        public async Task<bool> PlaceAsync(ComponentFile file, string sourcePath, string targetPath,
            AGR_PlacementTarget_e target, CancellationToken ct)
        {
            var sourceHash = await ComputeHashAsync(sourcePath, ct);
            if (file.Hash != sourceHash)
            {
                file.Hash = sourceHash;
                await _context.SaveChangesAsync(ct);
            }

            var copied = false;
            if (File.Exists(targetPath) && await ComputeHashAsync(targetPath, ct) == sourceHash)
            {
                _logger.LogDebug("Копия уже актуальна (хеш совпал): {Path}", targetPath);
            }
            else
            {
                await CopyAtomicallyAsync(sourcePath, targetPath, sourceHash, ct);
                copied = true;
                _logger.LogInformation("Файл размещён: {Source} -> {Target}", sourcePath, targetPath);
            }

            // Upsert по уникальному ключу (ComponentFileId, Target, Path) из SQL-скрипта 06.
            var placement = await _context.ArtifactPlacements
                .SingleOrDefaultAsync(p => p.ComponentFileId == file.Id && p.Target == target && p.Path == targetPath, ct);
            if (placement == null)
            {
                placement = new ArtifactPlacement
                {
                    ComponentFileId = file.Id,
                    Target = target,
                    Path = targetPath
                };
                _context.ArtifactPlacements.Add(placement);
            }
            placement.Hash = sourceHash;
            placement.State = AGR_PlacementState_e.Ok;
            placement.VerifiedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync(ct);

            return copied;
        }

        /// <summary>
        /// Пометить Outdated размещения прежних (меньших по номеру) версий того же компонента
        /// в тот же Target: после размещения новой версии копии старых версий устарели.
        /// Возвращает число помеченных размещений.
        /// </summary>
        public async Task<int> MarkPreviousVersionsOutdatedAsync(int componentId, int currentVersion,
            AGR_PlacementTarget_e target, CancellationToken ct)
        {
            var outdated = await _context.ArtifactPlacements
                .Where(p => p.Target == target &&
                            p.State == AGR_PlacementState_e.Ok &&
                            p.ComponentFile.ComponentVersion.ComponentId == componentId &&
                            p.ComponentFile.ComponentVersion.Version < currentVersion)
                .ToListAsync(ct);

            foreach (var placement in outdated)
                placement.State = AGR_PlacementState_e.Outdated;

            if (outdated.Count > 0)
            {
                await _context.SaveChangesAsync(ct);
                _logger.LogInformation(
                    "Размещения прежних версий компонента {ComponentId} помечены Outdated: {Count}",
                    componentId, outdated.Count);
            }
            return outdated.Count;
        }

        /// <summary>
        /// Копирование через временный файл в целевой папке + переименование
        /// (атомарно в пределах одного тома), с проверкой хеша результата.
        /// </summary>
        private static async Task CopyAtomicallyAsync(string sourcePath, string targetPath,
            string expectedHash, CancellationToken ct)
        {
            var directory = Path.GetDirectoryName(targetPath)!;
            Directory.CreateDirectory(directory);
            var tempPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read,
                                 FileShare.ReadWrite | FileShare.Delete,
                                 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var destination = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write,
                                 FileShare.None, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await source.CopyToAsync(destination, ct);
                }

                // Сетевая запись: сверяем хеш результата до подмены целевого файла.
                var copyHash = await ComputeHashAsync(tempPath, ct);
                if (copyHash != expectedHash)
                    throw new IOException($"Хеш копии не совпал с оригиналом: {targetPath}");

                File.Move(tempPath, targetPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }
        #endregion
    }
}
