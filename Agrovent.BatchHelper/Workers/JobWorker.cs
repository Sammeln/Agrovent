using System.Data;
using Agrovent.BatchHelper.Jobs;
using Agrovent.BatchHelper.Options;
using Agrovent.DAL;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Agrovent.BatchHelper.Workers
{
    /// <summary>
    /// Опрашивает очередь Jobs и выполняет задания через IJobHandler.
    /// Захват атомарный (UPDATE ... FOR UPDATE SKIP LOCKED) — безопасно при нескольких экземплярах службы.
    /// Доступ к БД — только через IServiceScopeFactory: отдельный scope (и DataContext) на каждое задание.
    /// </summary>
    public class JobWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<JobWorker> _logger;
        private readonly JobWorkerOptions _options;

        #region CTOR
        public JobWorker(IServiceScopeFactory scopeFactory,
                         IOptions<JobWorkerOptions> options,
                         ILogger<JobWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _options = options.Value;
            _logger = logger;
        }
        #endregion

        #region METHODS
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            _logger.LogInformation("JobWorker запущен, интервал опроса {PollIntervalSeconds} с",
                _options.PollIntervalSeconds);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // Очередь пуста — ждём; задание выполнено — сразу проверяем следующее.
                    var processed = await ProcessNextJobAsync(stoppingToken);
                    if (!processed)
                        await Task.Delay(TimeSpan.FromSeconds(_options.PollIntervalSeconds), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Ошибка цикла JobWorker, повтор через {PollIntervalSeconds} с",
                        _options.PollIntervalSeconds);
                    await Task.Delay(TimeSpan.FromSeconds(_options.PollIntervalSeconds), stoppingToken);
                }
            }

            _logger.LogInformation("JobWorker остановлен");
        }

        /// <summary>Захватить и выполнить одно задание. Возвращает false, если очередь пуста.</summary>
        private async Task<bool> ProcessNextJobAsync(CancellationToken ct)
        {
            using var scope = _scopeFactory.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<DataContext>();

            var jobId = await ClaimNextJobIdAsync(context, ct);
            if (jobId == null)
                return false;

            var job = await context.Jobs.FirstAsync(j => j.Id == jobId.Value, ct);
            var handler = scope.ServiceProvider.GetServices<IJobHandler>()
                .FirstOrDefault(h => h.Type == job.Type);

            if (handler == null)
            {
                job.Status = AGR_JobStatus_e.Failed;
                job.Error = $"Нет обработчика для типа задания '{job.Type}'";
                job.FinishedAt = DateTime.UtcNow;
                await context.SaveChangesAsync(CancellationToken.None);
                _logger.LogWarning("Задание {JobId}: нет обработчика для типа {JobType} -> Failed", job.Id, job.Type);
                return true;
            }

            _logger.LogInformation("Задание {JobId} ({JobType}) взято в работу, попытка {Attempts}/{MaxAttempts}",
                job.Id, job.Type, job.Attempts, job.MaxAttempts);

            try
            {
                await handler.HandleAsync(job, ct);
                job.Status = AGR_JobStatus_e.Done;
                job.Error = null;
                job.FinishedAt = DateTime.UtcNow;
                _logger.LogInformation("Задание {JobId} ({JobType}) выполнено", job.Id, job.Type);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Служба останавливается: вернуть задание в очередь без расхода попытки,
                // чтобы оно не зависло в Running.
                job.Status = AGR_JobStatus_e.Pending;
                job.StartedAt = null;
                job.Attempts--;
                _logger.LogInformation("Задание {JobId} ({JobType}) возвращено в очередь (остановка службы)",
                    job.Id, job.Type);
            }
            catch (FatalJobException ex)
            {
                job.Status = AGR_JobStatus_e.Failed;
                job.Error = ex.Message;
                job.FinishedAt = DateTime.UtcNow;
                _logger.LogWarning("Задание {JobId} ({JobType}) -> Failed без повторов: {Error}",
                    job.Id, job.Type, ex.Message);
            }
            catch (Exception ex)
            {
                job.Error = ex.ToString();
                if (job.Attempts >= job.MaxAttempts)
                {
                    job.Status = AGR_JobStatus_e.Failed;
                    job.FinishedAt = DateTime.UtcNow;
                    _logger.LogError(ex, "Задание {JobId} ({JobType}) -> Failed после {Attempts} попыток",
                        job.Id, job.Type, job.Attempts);
                }
                else
                {
                    job.Status = AGR_JobStatus_e.Pending;
                    job.StartedAt = null;
                    // Сначала фиксируем Pending, затем ждём: при остановке службы задание не останется Running.
                    await context.SaveChangesAsync(CancellationToken.None);
                    var retryDelay = Math.Max(1, _options.RetryDelaySeconds);
                    _logger.LogWarning(ex,
                        "Задание {JobId} ({JobType}) вернётся в очередь через {RetryDelay} с, попытка {Attempts}/{MaxAttempts}",
                        job.Id, job.Type, retryDelay, job.Attempts, job.MaxAttempts);
                    await Task.Delay(TimeSpan.FromSeconds(retryDelay), ct);
                    return true;
                }
            }

            // Статус фиксируем даже при остановке службы (токен не передаём сознательно).
            await context.SaveChangesAsync(CancellationToken.None);
            return true;
        }

        /// <summary>
        /// Атомарный захват следующего Pending-задания: блокировка строки с SKIP LOCKED,
        /// сразу Running + StartedAt + инкремент Attempts. Возвращает Id захваченного задания или null.
        /// </summary>
        private static async Task<long?> ClaimNextJobIdAsync(DataContext context, CancellationToken ct)
        {
            var connection = context.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync(ct);

            await using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE \"Jobs\" " +
                "SET \"Status\" = 'Running', \"StartedAt\" = now(), \"Attempts\" = \"Attempts\" + 1 " +
                "WHERE \"Id\" = (" +
                "    SELECT \"Id\" FROM \"Jobs\" " +
                "    WHERE \"Status\" = 'Pending' " +
                "    ORDER BY \"Priority\", \"CreatedAt\" " +
                "    FOR UPDATE SKIP LOCKED " +
                "    LIMIT 1) " +
                "RETURNING \"Id\"";

            var result = await command.ExecuteScalarAsync(ct);
            return result is long id ? id : null;
        }
        #endregion
    }
}
