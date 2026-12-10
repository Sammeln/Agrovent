using System.Text.Json;
using Agrovent.DAL;
using AgroventInfrastructure.Entities.Erp;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Agrovent.Dispatcher.Services
{
    /// <summary>
    /// Вкладка «Задания» + постановка команд BatchHelper из контекстного меню строки
    /// (без ручного JSON — решение KN от 2026-11-27). Задания читает JobWorker BatchHelper.
    /// </summary>
    public class JobService
    {
        private readonly IDbContextFactory<DataContext> _factory;
        private readonly DispatcherOptions _options;

        #region CTOR
        public JobService(IDbContextFactory<DataContext> factory, IOptions<DispatcherOptions> options)
        {
            _factory = factory;
            _options = options.Value;
        }
        #endregion

        #region METHODS
        /// <summary>Последние задания очереди (новые сверху).</summary>
        public async Task<List<Job>> GetRecentJobsAsync(CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            return await db.Jobs
                .OrderByDescending(j => j.CreatedAt)
                .Take(_options.JobsTake)
                .AsNoTracking()
                .ToListAsync(ct);
        }

        /// <summary>Метки синхронизации зеркал ERP (сигнал «зеркало устарело»).</summary>
        public async Task<List<SyncState>> GetSyncStatesAsync(CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            return await db.SyncStates.AsNoTracking().ToListAsync(ct);
        }

        /// <summary>
        /// Контекстная команда строки «Обновить в папке производства»:
        /// ставит задание UpdatePlacement {"componentVersionId": N} с ручным приоритетом 100
        /// (как AGR_ReleaseService — ручные обслуживаются раньше плановых 150).
        /// </summary>
        public async Task<long> EnqueueUpdatePlacementAsync(int componentVersionId, CancellationToken ct = default)
            => (await EnqueueUpdatePlacementBatchAsync(new[] { componentVersionId }, ct))[0];

        /// <summary>
        /// Групповая постановка UpdatePlacement для отмеченных строк списка компонентов.
        /// Если файлы в целевой папке уже лежат и совпадают по хешу, PlacementService
        /// копировать не будет — только зарегистрирует размещения.
        /// </summary>
        public async Task<List<long>> EnqueueUpdatePlacementBatchAsync(IReadOnlyCollection<int> componentVersionIds, CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var jobs = componentVersionIds
                .Distinct()
                .Select(id => new Job
                {
                    Type = AGR_JobType_e.UpdatePlacement,
                    Status = AGR_JobStatus_e.Pending,
                    ComponentVersionId = id,
                    Payload = JsonSerializer.Serialize(new { componentVersionId = id }),
                    Priority = 100
                })
                .ToList();
            db.Jobs.AddRange(jobs);
            await db.SaveChangesAsync(ct);
            return jobs.Select(j => j.Id).ToList();
        }

        /// <summary>Групповая постановка WriteGeo для отмеченных версий.</summary>
        public async Task<List<long>> EnqueueWriteGeoBatchAsync(IReadOnlyCollection<int> componentVersionIds, CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var jobs = componentVersionIds
                .Distinct()
                .Select(id => new Job
                {
                    Type = AGR_JobType_e.WriteGeo,
                    Status = AGR_JobStatus_e.Pending,
                    ComponentVersionId = id,
                    Payload = JsonSerializer.Serialize(new { componentVersionId = id }),
                    Priority = 100
                })
                .ToList();
            db.Jobs.AddRange(jobs);
            await db.SaveChangesAsync(ct);
            return jobs.Select(j => j.Id).ToList();
        }

        /// <summary>
        /// Ручной запуск синхронизации зеркала ERP с вкладки «Задания».
        /// Payload как в ранбуке: SyncClassifier — пусто (инкремент) или {"full": true};
        /// SyncBom — {"full": true}; SyncLabour и SyncRemainders — пусто (полная).
        /// </summary>
        public async Task<long> EnqueueSyncAsync(AGR_JobType_e type, string? payload = null, CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var job = new Job
            {
                Type = type,
                Status = AGR_JobStatus_e.Pending,
                Payload = payload,
                Priority = 100
            };
            db.Jobs.Add(job);
            await db.SaveChangesAsync(ct);
            return job.Id;
        }
        #endregion
    }
}
