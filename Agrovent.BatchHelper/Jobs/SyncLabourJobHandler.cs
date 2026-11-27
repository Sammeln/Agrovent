using System.Diagnostics;
using Agrovent.BatchHelper.Services;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Зеркало трудоёмкостей V_ClssArea.
    /// Без Payload — полная сверка (ночная). Payload {"article": N} — ручное обновление
    /// одного артикула (кейс технологического модуля: деталь только что сохранена в PDM,
    /// а техпроцесс в AVA уже есть — технолог видит его, не переписывая заново).
    /// </summary>
    public class SyncLabourJobHandler : IJobHandler
    {
        private readonly OracleErpReader _reader;
        private readonly ErpMirrorWriter _writer;
        private readonly ILogger<SyncLabourJobHandler> _logger;

        #region CTOR
        public SyncLabourJobHandler(OracleErpReader reader, ErpMirrorWriter writer,
            ILogger<SyncLabourJobHandler> logger)
        {
            _reader = reader;
            _writer = writer;
            _logger = logger;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type => AGR_JobType_e.SyncLabour;
        #endregion

        #region METHODS
        public async Task HandleAsync(Job job, CancellationToken ct)
        {
            var payload = SyncJobPayload.Parse(job.Payload);
            var stopwatch = Stopwatch.StartNew();

            long rows;
            string note;
            if (!payload.Article.HasValue || payload.Full)
            {
                rows = await _writer.UpsertLabourFullAsync(_reader.ReadLabourAsync(null, ct), ct);
                note = "полная сверка";
            }
            else
            {
                var list = new List<AgroventInfrastructure.Entities.Erp.ErpLabourMirror>();
                await foreach (var row in _reader.ReadLabourAsync(payload.Article.Value, ct))
                    list.Add(row);
                rows = await _writer.ReplaceLabourForArticleAsync(payload.Article.Value, list, ct);
                note = $"артикул {payload.Article}";
            }

            await _writer.MarkSyncedAsync(AGR_SyncSource_e.Labour, rows,
                stopwatch.ElapsedMilliseconds, note, ct);
            _logger.LogInformation("Трудоёмкости: {Note}, записано {Rows} строк за {Duration} мс",
                note, rows, stopwatch.ElapsedMilliseconds);
        }
        #endregion
    }
}
