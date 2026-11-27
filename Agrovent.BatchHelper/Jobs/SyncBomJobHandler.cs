using System.Diagnostics;
using Agrovent.BatchHelper.Services;
using AgroventInfrastructure.Entities.Erp;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Зеркало состава v_gdscompl_i.
    /// Без Payload — полная сверка (ночная). Payload {"article": N} — ручное обновление
    /// одного изделия; {"article": N, "cascade": true} (по умолчанию) — каскадно вниз
    /// по всем вложенным подсборкам и деталям.
    /// </summary>
    public class SyncBomJobHandler : IJobHandler
    {
        private readonly OracleErpReader _reader;
        private readonly ErpMirrorWriter _writer;
        private readonly ILogger<SyncBomJobHandler> _logger;

        #region CTOR
        public SyncBomJobHandler(OracleErpReader reader, ErpMirrorWriter writer,
            ILogger<SyncBomJobHandler> logger)
        {
            _reader = reader;
            _writer = writer;
            _logger = logger;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type => AGR_JobType_e.SyncBom;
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
                _logger.LogInformation("Состав: полная сверка (~274k строк, до 15 минут)...");
                rows = await _writer.UpsertBomFullAsync(_reader.ReadBomAsync(null, ct), ct);
                note = "полная сверка";
            }
            else
            {
                rows = await RefreshCascadeAsync(payload.Article.Value, payload.Cascade, ct);
                note = $"артикул {payload.Article}" + (payload.Cascade ? " + каскад" : " (без каскада)");
            }

            await _writer.MarkSyncedAsync(AGR_SyncSource_e.Bom, rows,
                stopwatch.ElapsedMilliseconds, note, ct);
            _logger.LogInformation("Состав: {Note}, записано {Rows} строк за {Duration} мс",
                note, rows, stopwatch.ElapsedMilliseconds);
        }

        /// <summary>
        /// Обход в ширину от корневого артикула: обновить строки родителя,
        /// собрать детей (ArticleIn) и спуститься ниже. Защита от циклов — visited.
        /// </summary>
        private async Task<long> RefreshCascadeAsync(int rootArticle, bool cascade, CancellationToken ct)
        {
            long totalRows = 0;
            var visited = new HashSet<int>();
            var queue = new Queue<int>();
            queue.Enqueue(rootArticle);

            while (queue.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var parent = queue.Dequeue();
                if (!visited.Add(parent))
                    continue;

                var rows = new List<ErpBomMirror>();
                await foreach (var row in _reader.ReadBomAsync(parent, ct))
                    rows.Add(row);

                totalRows += await _writer.ReplaceBomForArticleAsync(parent, rows, ct);
                _logger.LogInformation("Состав: артикул {Article} — {Rows} позиций", parent, rows.Count);

                if (cascade)
                {
                    foreach (var row in rows)
                    {
                        if (!visited.Contains(row.ArticleIn))
                            queue.Enqueue(row.ArticleIn);
                    }
                }
            }

            _logger.LogInformation("Состав: каскад от {Root} — обновлено {Count} артикулов",
                rootArticle, visited.Count);
            return totalRows;
        }
        #endregion
    }
}
