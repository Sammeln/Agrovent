using Agrovent.BatchHelper.Options;
using Agrovent.DAL;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Agrovent.BatchHelper.Workers
{
    /// <summary>
    /// Планировщик синхронизаций ERP (этап 2.1). Сам данные не двигает:
    /// ставит задания в очередь Jobs (SyncClassifier/SyncRemainders — днём по интервалу;
    /// полные сверки классификатора/состава/трудоёмкостей — ночью по часам из конфига),
    /// выполняет их JobWorker. Ручные задания ставятся напрямую в Jobs (позже — кнопкой из Dispatcher).
    /// Доступ к БД — только через IServiceScopeFactory (правило проекта).
    /// </summary>
    public class SyncWorker : BackgroundService
    {
        // Приоритет заданий по расписанию ниже ручных (100) — ручные обслуживаются первыми.
        private const int ScheduledPriority = 150;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<SyncWorker> _logger;
        private readonly SyncWorkerOptions _options;

        #region CTOR
        public SyncWorker(IServiceScopeFactory scopeFactory,
                          IOptions<SyncWorkerOptions> options,
                          ILogger<SyncWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _options = options.Value;
            _logger = logger;
        }
        #endregion

        #region METHODS
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled)
            {
                _logger.LogInformation("SyncWorker отключён (SyncWorker:Enabled = false). " +
                    "Ручные задания синхронизации через таблицу Jobs работают и так");
                return;
            }

            _logger.LogInformation(
                "SyncWorker запущен: инкремент классификатора+остатки каждые {Increment} мин " +
                "с {Start}:00 до {End}:00; ночные полные сверки: классификатор {ClassifierHour}:00, " +
                "состав {BomHour}:00, трудоёмкости {LabourHour}:00",
                _options.IncrementIntervalMinutes, _options.WorkDayStartHour, _options.WorkDayEndHour,
                _options.ClassifierFullHour, _options.BomFullHour, _options.LabourFullHour);

            var lastIncrement = DateTime.MinValue;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var now = DateTime.Now;

                    using (var scope = _scopeFactory.CreateScope())
                    {
                        var context = scope.ServiceProvider.GetRequiredService<DataContext>();

                        // Дневной инкремент: новые артикулы классификатора + остатки.
                        if (now.Hour >= _options.WorkDayStartHour && now.Hour < _options.WorkDayEndHour &&
                            now - lastIncrement >= TimeSpan.FromMinutes(_options.IncrementIntervalMinutes))
                        {
                            await TryEnqueueJobAsync(context, AGR_JobType_e.SyncClassifier, null, stoppingToken);
                            await TryEnqueueJobAsync(context, AGR_JobType_e.SyncRemainders, null, stoppingToken);
                            lastIncrement = now;
                        }

                        // Ночные полные сверки (раз в сутки, контроль по SyncStates.SyncedAt).
                        await TryEnqueueNightlyAsync(context, AGR_JobType_e.SyncClassifier, "{\"full\": true}",
                            _options.ClassifierFullHour, AGR_SyncSource_e.Classifier, now, stoppingToken);
                        await TryEnqueueNightlyAsync(context, AGR_JobType_e.SyncBom, null,
                            _options.BomFullHour, AGR_SyncSource_e.Bom, now, stoppingToken);
                        await TryEnqueueNightlyAsync(context, AGR_JobType_e.SyncLabour, null,
                            _options.LabourFullHour, AGR_SyncSource_e.Labour, now, stoppingToken);
                    }

                    await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Ошибка цикла SyncWorker, повтор через 1 мин");
                    await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
                }
            }

            _logger.LogInformation("SyncWorker остановлен");
        }

        /// <summary>
        /// Ночная сверка: в указанный час ставит задание, если сегодня оно ещё не выполнялось
        /// (SyncedAt в SyncStates старше текущей локальной даты).
        /// </summary>
        private async Task TryEnqueueNightlyAsync(DataContext context, AGR_JobType_e type, string? payload,
            int hour, AGR_SyncSource_e source, DateTime now, CancellationToken ct)
        {
            if (now.Hour != hour)
                return;

            var state = await context.SyncStates.FirstOrDefaultAsync(s => s.Source == source, ct);
            if (state != null && state.SyncedAt.ToLocalTime().Date >= now.Date)
                return; // сегодня уже синхронизировано

            await TryEnqueueJobAsync(context, type, payload, ct);
        }

        /// <summary>Поставить задание, если такого типа ещё нет в Pending/Running (защита от дублей).</summary>
        private async Task<bool> TryEnqueueJobAsync(DataContext context, AGR_JobType_e type,
            string? payload, CancellationToken ct)
        {
            var exists = await context.Jobs.AnyAsync(j => j.Type == type &&
                (j.Status == AGR_JobStatus_e.Pending || j.Status == AGR_JobStatus_e.Running), ct);
            
            if (exists)
                return false;

            context.Jobs.Add(new Job
            {
                Type = type,
                Payload = payload,
                Priority = ScheduledPriority
            });
            await context.SaveChangesAsync(ct);
            _logger.LogInformation("SyncWorker: в очередь добавлено задание {JobType}{Payload}",
                type, payload == null ? "" : $" ({payload})");
            return true;
        }
        #endregion
    }
}
