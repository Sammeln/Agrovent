using Agrovent.BatchHelper.Services;
using Agrovent.DAL;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Сверка размещений с диском (этап 2.7, отложено из 2.4 — решение KN).
    /// Обход всех ArtifactPlacements: файл по Path отсутствует → Missing;
    /// хеш копии не совпадает с хешем оригинала (ComponentFiles.Hash) → Outdated;
    /// совпадает → Ok. VerifiedAt = now у всех проверенных, Hash обновляется фактическим.
    /// Payload не нужен. Диспетчер — кнопка «Проверить размещения» в Dispatcher.
    /// </summary>
    public class VerifyPlacementsJobHandler : IJobHandler
    {
        private readonly DataContext _context;
        private readonly ILogger<VerifyPlacementsJobHandler> _logger;

        #region CTOR
        public VerifyPlacementsJobHandler(DataContext context, ILogger<VerifyPlacementsJobHandler> logger)
        {
            _context = context;
            _logger = logger;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type => AGR_JobType_e.VerifyPlacements;
        #endregion

        #region METHODS
        public async Task HandleAsync(Job job, CancellationToken ct)
        {
            var placements = await _context.ArtifactPlacements
                .Include(p => p.ComponentFile)
                .ToListAsync(ct);

            var ok = 0;
            var missing = 0;
            var outdated = 0;
            var skipped = 0;

            foreach (var placement in placements)
            {
                ct.ThrowIfCancellationRequested();

                // Оригинал без хеша или путь пуст — сверять не с чем, запись не трогаем.
                var sourceHash = placement.ComponentFile?.Hash;
                if (string.IsNullOrEmpty(sourceHash) || string.IsNullOrWhiteSpace(placement.Path))
                {
                    skipped++;
                    continue;
                }

                if (!File.Exists(placement.Path))
                {
                    placement.State = AGR_PlacementState_e.Missing;
                    missing++;
                }
                else
                {
                    var diskHash = await PlacementService.ComputeHashAsync(placement.Path, ct);
                    placement.Hash = diskHash;
                    if (diskHash == sourceHash)
                    {
                        placement.State = AGR_PlacementState_e.Ok;
                        ok++;
                    }
                    else
                    {
                        // Копия на диске не соответствует оригиналу (перезаписана/устарела).
                        placement.State = AGR_PlacementState_e.Outdated;
                        outdated++;
                    }
                }
                placement.VerifiedAt = DateTime.UtcNow;

                var checkedCount = ok + missing + outdated;
                if (checkedCount % 100 == 0)
                {
                    await _context.SaveChangesAsync(ct);
                    _logger.LogInformation("VerifyPlacements: проверено {Checked}/{Total} (Ok {Ok}, Missing {Missing}, Outdated {Outdated})",
                        checkedCount, placements.Count, ok, missing, outdated);
                }
            }

            await _context.SaveChangesAsync(ct);
            _logger.LogInformation(
                "VerifyPlacements завершён: всего {Total}, Ok {Ok}, Missing {Missing}, Outdated {Outdated}, пропущено без хеша {Skipped}",
                placements.Count, ok, missing, outdated, skipped);
        }
        #endregion
    }
}
