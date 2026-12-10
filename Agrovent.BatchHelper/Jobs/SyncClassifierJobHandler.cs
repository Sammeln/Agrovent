using System.Diagnostics;
using Agrovent.BatchHelper.Services;
using Agrovent.DAL;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Зеркало классификатора V_GDSCLSS.
    /// Без Payload — инкремент: сверка MAX(IGDSCLSSID) в Oracle с MAX(Article) зеркала,
    /// новые артикулы догружаются. Payload {"full": true} — полная сверка (ночная/ручная).
    /// </summary>
    public class SyncClassifierJobHandler : IJobHandler
    {
        private readonly OracleErpReader _reader;
        private readonly ErpMirrorWriter _writer;
        private readonly DataContext _context;
        private readonly ILogger<SyncClassifierJobHandler> _logger;

        #region CTOR
        public SyncClassifierJobHandler(OracleErpReader reader, ErpMirrorWriter writer,
            DataContext context, ILogger<SyncClassifierJobHandler> logger)
        {
            _reader = reader;
            _writer = writer;
            _context = context;
            _logger = logger;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type => AGR_JobType_e.SyncClassifier;
        #endregion

        #region METHODS
        public async Task HandleAsync(Job job, CancellationToken ct)
        {
            var payload = SyncJobPayload.Parse(job.Payload);
            var stopwatch = Stopwatch.StartNew();

            // Курсор самовосстанавливается по зеркалу, но служебный артикул AVA не должен
            // блокировать инкремент, даже если он уже был записан в PostgreSQL ранее.
            var cursor = await _context.AvaArticles
                .Where(a => a.Article != OracleErpReader.IgnoredServiceArticle)
                .MaxAsync(a => (int?)a.Article, ct) ?? 0;

            long rows;
            string note;
            if (payload.Full)
            {
                _logger.LogInformation("Классификатор: полная сверка (~81k строк, несколько минут)...");
                rows = await _writer.UpsertClassifierAsync(_reader.ReadClassifierAsync(null, ct), ct);
                note = "полная сверка";
            }
            else
            {
                var oracleMax = await _reader.GetClassifierMaxIdAsync(ct);
                if (oracleMax <= cursor)
                {
                    rows = 0;
                    note = $"без изменений (max {oracleMax})";
                }
                else
                {
                    _logger.LogInformation("Классификатор: инкремент {Cursor} -> {OracleMax}", cursor, oracleMax);
                    rows = await _writer.UpsertClassifierAsync(_reader.ReadClassifierAsync(cursor, ct), ct);
                    note = $"инкремент {cursor} -> {oracleMax}";
                }
            }

            await _writer.MarkSyncedAsync(AGR_SyncSource_e.Classifier, rows,
                stopwatch.ElapsedMilliseconds, note, ct);
            _logger.LogInformation("Классификатор: {Note}, записано {Rows} строк за {Duration} мс",
                note, rows, stopwatch.ElapsedMilliseconds);
        }
        #endregion
    }
}
