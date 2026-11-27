using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Тестовое задание (приёмка каркаса 2.2): пишет Payload в лог и завершает успехом.
    /// </summary>
    public class TestJobHandler : IJobHandler
    {
        private readonly ILogger<TestJobHandler> _logger;

        #region CTOR
        public TestJobHandler(ILogger<TestJobHandler> logger)
        {
            _logger = logger;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type => AGR_JobType_e.Test;
        #endregion

        #region METHODS
        public async Task HandleAsync(Job job, CancellationToken ct)
        {
            _logger.LogInformation("Тестовое задание {JobId}: Payload = {Payload}",
                job.Id, string.IsNullOrWhiteSpace(job.Payload) ? "<пусто>" : job.Payload);

            // Имитация работы, чтобы в логе был виден переход Running -> Done.
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
        #endregion
    }
}
