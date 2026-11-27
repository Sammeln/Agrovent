using System.Diagnostics;
using Agrovent.BatchHelper.Services;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Зеркало остатков (V_LINKFIXOST_NOT_GROUP -> AvaArticles.Count).
    /// Обновляет только Count существующих артикулов.
    /// </summary>
    public class SyncRemaindersJobHandler : IJobHandler
    {
        private readonly OracleErpReader _reader;
        private readonly ErpMirrorWriter _writer;
        private readonly ILogger<SyncRemaindersJobHandler> _logger;

        #region CTOR
        public SyncRemaindersJobHandler(OracleErpReader reader, ErpMirrorWriter writer,
            ILogger<SyncRemaindersJobHandler> logger)
        {
            _reader = reader;
            _writer = writer;
            _logger = logger;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type => AGR_JobType_e.SyncRemainders;
        #endregion

        #region METHODS
        public async Task HandleAsync(Job job, CancellationToken ct)
        {
            var stopwatch = Stopwatch.StartNew();
            var rows = await _writer.UpsertRemaindersAsync(_reader.ReadRemaindersAsync(ct), ct);
            await _writer.MarkSyncedAsync(AGR_SyncSource_e.Remainders, rows,
                stopwatch.ElapsedMilliseconds, null, ct);
            _logger.LogInformation("Остатки: обновлено {Rows} артикулов за {Duration} мс",
                rows, stopwatch.ElapsedMilliseconds);
        }
        #endregion
    }
}
