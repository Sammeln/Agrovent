using System.Data;
using Agrovent.DAL;
using AgroventInfrastructure.Entities.Components;
using AgroventInfrastructure.Entities.Erp;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Agrovent.BatchHelper.Services
{
    /// <summary>
    /// Запись зеркала ERP в PostgreSQL: COPY во временную таблицу + INSERT … ON CONFLICT
    /// (вместо построчного EF из AvaWatcher). Scoped: одно задание — один экземпляр.
    /// </summary>
    public class ErpMirrorWriter
    {
        private readonly DataContext _context;
        private readonly ILogger<ErpMirrorWriter> _logger;

        #region CTOR
        public ErpMirrorWriter(DataContext context, ILogger<ErpMirrorWriter> logger)
        {
            _context = context;
            _logger = logger;
        }
        #endregion

        #region METHODS

        /// <summary>Классификатор: upsert всех полей, кроме Count (остатки пишет SyncRemainders).</summary>
        public async Task<long> UpsertClassifierAsync(IAsyncEnumerable<AvaArticleModel> rows, CancellationToken ct)
        {
            return await RunInTempTableAsync(
                ct,
                createTemp: "CREATE TEMP TABLE tmp_classifier (" +
                    "\"Article\" integer, \"Name\" text, \"Type\" text, \"PartNumber\" text, \"Brand\" text, " +
                    "\"Company\" text, \"MainUOM\" text, \"SecondaryUOM\" text, \"ArchiveType\" text) ON COMMIT DROP",
                copySql: "COPY tmp_classifier (\"Article\", \"Name\", \"Type\", \"PartNumber\", \"Brand\", " +
                    "\"Company\", \"MainUOM\", \"SecondaryUOM\", \"ArchiveType\") FROM STDIN (FORMAT BINARY)",
                writeRow: async (importer, row, token) =>
                {
                    await importer.StartRowAsync(token);
                    await importer.WriteAsync(row.Article, NpgsqlDbType.Integer, token);
                    await WriteTextAsync(importer, row.Name, token);
                    await WriteTextAsync(importer, row.Type, token);
                    await WriteTextAsync(importer, row.PartNumber, token);
                    await WriteTextAsync(importer, row.Brand, token);
                    await WriteTextAsync(importer, row.Company, token);
                    await WriteTextAsync(importer, row.MainUOM, token);
                    await WriteTextAsync(importer, row.SecondaryUOM, token);
                    await WriteTextAsync(importer, row.ArchiveType, token);
                },
                rows,
                finishSql: "INSERT INTO \"AvaArticles\" (\"Article\", \"Name\", \"Type\", \"PartNumber\", \"Brand\", " +
                    "\"Company\", \"MainUOM\", \"SecondaryUOM\", \"ArchiveType\") " +
                    "SELECT \"Article\", \"Name\", \"Type\", \"PartNumber\", \"Brand\", " +
                    "\"Company\", \"MainUOM\", \"SecondaryUOM\", \"ArchiveType\" FROM tmp_classifier " +
                    "ON CONFLICT (\"Article\") DO UPDATE SET " +
                    "\"Name\" = EXCLUDED.\"Name\", \"Type\" = EXCLUDED.\"Type\", " +
                    "\"PartNumber\" = EXCLUDED.\"PartNumber\", \"Brand\" = EXCLUDED.\"Brand\", " +
                    "\"Company\" = EXCLUDED.\"Company\", \"MainUOM\" = EXCLUDED.\"MainUOM\", " +
                    "\"SecondaryUOM\" = EXCLUDED.\"SecondaryUOM\", \"ArchiveType\" = EXCLUDED.\"ArchiveType\"");
        }

        /// <summary>Остатки: обновление только Count. Новых артикулов остатки не создают — их догонит классификатор.</summary>
        public async Task<long> UpsertRemaindersAsync(IAsyncEnumerable<KeyValuePair<int, decimal?>> rows, CancellationToken ct)
        {
            return await RunInTempTableAsync(
                ct,
                createTemp: "CREATE TEMP TABLE tmp_remainders (\"Article\" integer, \"Count\" numeric(18,6)) ON COMMIT DROP",
                copySql: "COPY tmp_remainders (\"Article\", \"Count\") FROM STDIN (FORMAT BINARY)",
                writeRow: async (importer, row, token) =>
                {
                    await importer.StartRowAsync(token);
                    await importer.WriteAsync(row.Key, NpgsqlDbType.Integer, token);
                    if (row.Value.HasValue)
                        await importer.WriteAsync(row.Value.Value, NpgsqlDbType.Numeric, token);
                    else
                        await importer.WriteNullAsync(token);
                },
                rows,
                finishSql: "INSERT INTO \"AvaArticles\" (\"Article\", \"Count\") " +
                    "SELECT \"Article\", \"Count\" FROM tmp_remainders " +
                    "ON CONFLICT (\"Article\") DO UPDATE SET \"Count\" = EXCLUDED.\"Count\"");
        }

        /// <summary>Полная сверка состава: upsert по ComplId + удаление строк, которых больше нет в ERP.</summary>
        public async Task<long> UpsertBomFullAsync(IAsyncEnumerable<ErpBomMirror> rows, CancellationToken ct)
        {
            return await RunInTempTableAsync(
                ct,
                createTemp: "CREATE TEMP TABLE tmp_bom (" +
                    "\"ComplId\" bigint, \"Article\" integer, \"ArticleIn\" integer, \"Qnt\" numeric(18,6), " +
                    "\"TypeIdIn\" integer, \"UnitIdIn\" integer, \"UnitNameIn\" text, \"PosOrder\" integer) ON COMMIT DROP",
                copySql: "COPY tmp_bom (\"ComplId\", \"Article\", \"ArticleIn\", \"Qnt\", " +
                    "\"TypeIdIn\", \"UnitIdIn\", \"UnitNameIn\", \"PosOrder\") FROM STDIN (FORMAT BINARY)",
                writeRow: WriteBomRowAsync,
                rows,
                finishSql: "INSERT INTO \"ErpBomMirror\" (\"ComplId\", \"Article\", \"ArticleIn\", \"Qnt\", " +
                    "\"TypeIdIn\", \"UnitIdIn\", \"UnitNameIn\", \"PosOrder\") " +
                    "SELECT \"ComplId\", \"Article\", \"ArticleIn\", \"Qnt\", " +
                    "\"TypeIdIn\", \"UnitIdIn\", \"UnitNameIn\", \"PosOrder\" FROM tmp_bom " +
                    "ON CONFLICT (\"ComplId\") DO UPDATE SET " +
                    "\"Article\" = EXCLUDED.\"Article\", \"ArticleIn\" = EXCLUDED.\"ArticleIn\", " +
                    "\"Qnt\" = EXCLUDED.\"Qnt\", \"TypeIdIn\" = EXCLUDED.\"TypeIdIn\", " +
                    "\"UnitIdIn\" = EXCLUDED.\"UnitIdIn\", \"UnitNameIn\" = EXCLUDED.\"UnitNameIn\", " +
                    "\"PosOrder\" = EXCLUDED.\"PosOrder\";" +
                    "DELETE FROM \"ErpBomMirror\" WHERE \"ComplId\" NOT IN (SELECT \"ComplId\" FROM tmp_bom)");
        }

        /// <summary>Состав одного родителя (ручной запуск): полная замена его строк.</summary>
        public async Task<long> ReplaceBomForArticleAsync(int article, List<ErpBomMirror> rows, CancellationToken ct)
        {
            return await RunInTempTableAsync(
                ct,
                createTemp: "CREATE TEMP TABLE tmp_bom (" +
                    "\"ComplId\" bigint, \"Article\" integer, \"ArticleIn\" integer, \"Qnt\" numeric(18,6), " +
                    "\"TypeIdIn\" integer, \"UnitIdIn\" integer, \"UnitNameIn\" text, \"PosOrder\" integer) ON COMMIT DROP",
                copySql: "COPY tmp_bom (\"ComplId\", \"Article\", \"ArticleIn\", \"Qnt\", " +
                    "\"TypeIdIn\", \"UnitIdIn\", \"UnitNameIn\", \"PosOrder\") FROM STDIN (FORMAT BINARY)",
                writeRow: WriteBomRowAsync,
                ToAsync(rows),
                finishSql: $"DELETE FROM \"ErpBomMirror\" WHERE \"Article\" = {article};" +
                    "INSERT INTO \"ErpBomMirror\" (\"ComplId\", \"Article\", \"ArticleIn\", \"Qnt\", " +
                    "\"TypeIdIn\", \"UnitIdIn\", \"UnitNameIn\", \"PosOrder\") " +
                    "SELECT \"ComplId\", \"Article\", \"ArticleIn\", \"Qnt\", " +
                    "\"TypeIdIn\", \"UnitIdIn\", \"UnitNameIn\", \"PosOrder\" FROM tmp_bom");
        }

        /// <summary>Полная сверка трудоёмкостей: upsert по LabourId + удаление отсутствующих в ERP.</summary>
        public async Task<long> UpsertLabourFullAsync(IAsyncEnumerable<ErpLabourMirror> rows, CancellationToken ct)
        {
            return await RunInTempTableAsync(
                ct,
                createTemp: "CREATE TEMP TABLE tmp_labour (" +
                    "\"LabourId\" bigint, \"Article\" integer, \"PartNumber\" text, \"DeputyId\" integer, " +
                    "\"DeputyName\" text, \"OpOrder\" integer, \"OpName\" text, \"Unit\" text, " +
                    "\"Labour\" numeric(18,6)) ON COMMIT DROP",
                copySql: "COPY tmp_labour (\"LabourId\", \"Article\", \"PartNumber\", \"DeputyId\", " +
                    "\"DeputyName\", \"OpOrder\", \"OpName\", \"Unit\", \"Labour\") FROM STDIN (FORMAT BINARY)",
                writeRow: WriteLabourRowAsync,
                rows,
                finishSql: "INSERT INTO \"ErpLabourMirror\" (\"LabourId\", \"Article\", \"PartNumber\", \"DeputyId\", " +
                    "\"DeputyName\", \"OpOrder\", \"OpName\", \"Unit\", \"Labour\") " +
                    "SELECT \"LabourId\", \"Article\", \"PartNumber\", \"DeputyId\", " +
                    "\"DeputyName\", \"OpOrder\", \"OpName\", \"Unit\", \"Labour\" FROM tmp_labour " +
                    "ON CONFLICT (\"LabourId\") DO UPDATE SET " +
                    "\"Article\" = EXCLUDED.\"Article\", \"PartNumber\" = EXCLUDED.\"PartNumber\", " +
                    "\"DeputyId\" = EXCLUDED.\"DeputyId\", \"DeputyName\" = EXCLUDED.\"DeputyName\", " +
                    "\"OpOrder\" = EXCLUDED.\"OpOrder\", \"OpName\" = EXCLUDED.\"OpName\", " +
                    "\"Unit\" = EXCLUDED.\"Unit\", \"Labour\" = EXCLUDED.\"Labour\";" +
                    "DELETE FROM \"ErpLabourMirror\" WHERE \"LabourId\" NOT IN (SELECT \"LabourId\" FROM tmp_labour)");
        }

        /// <summary>Трудоёмкости одного артикула (ручной запуск): полная замена его строк.</summary>
        public async Task<long> ReplaceLabourForArticleAsync(int article, List<ErpLabourMirror> rows, CancellationToken ct)
        {
            return await RunInTempTableAsync(
                ct,
                createTemp: "CREATE TEMP TABLE tmp_labour (" +
                    "\"LabourId\" bigint, \"Article\" integer, \"PartNumber\" text, \"DeputyId\" integer, " +
                    "\"DeputyName\" text, \"OpOrder\" integer, \"OpName\" text, \"Unit\" text, " +
                    "\"Labour\" numeric(18,6)) ON COMMIT DROP",
                copySql: "COPY tmp_labour (\"LabourId\", \"Article\", \"PartNumber\", \"DeputyId\", " +
                    "\"DeputyName\", \"OpOrder\", \"OpName\", \"Unit\", \"Labour\") FROM STDIN (FORMAT BINARY)",
                writeRow: WriteLabourRowAsync,
                ToAsync(rows),
                finishSql: $"DELETE FROM \"ErpLabourMirror\" WHERE \"Article\" = {article};" +
                    "INSERT INTO \"ErpLabourMirror\" (\"LabourId\", \"Article\", \"PartNumber\", \"DeputyId\", " +
                    "\"DeputyName\", \"OpOrder\", \"OpName\", \"Unit\", \"Labour\") " +
                    "SELECT \"LabourId\", \"Article\", \"PartNumber\", \"DeputyId\", " +
                    "\"DeputyName\", \"OpOrder\", \"OpName\", \"Unit\", \"Labour\" FROM tmp_labour");
        }

        /// <summary>Метка синхронизации для мониторинга/Dispatcher (этап 2.7).</summary>
        public async Task MarkSyncedAsync(AGR_SyncSource_e source, long rowsCount, long durationMs,
            string? note, CancellationToken ct)
        {
            var state = await _context.SyncStates.FirstOrDefaultAsync(s => s.Source == source, ct);
            if (state == null)
            {
                state = new SyncState { Source = source };
                _context.SyncStates.Add(state);
            }
            state.SyncedAt = DateTime.UtcNow;
            state.RowsCount = rowsCount;
            state.DurationMs = durationMs;
            state.Note = note;
            await _context.SaveChangesAsync(ct);
        }

        private async Task<long> RunInTempTableAsync<T>(
            CancellationToken ct,
            string createTemp,
            string copySql,
            Func<NpgsqlBinaryImporter, T, CancellationToken, Task> writeRow,
            IAsyncEnumerable<T> rows,
            string finishSql)
        {
            var connection = (NpgsqlConnection)_context.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync(ct);

            await using var transaction = await connection.BeginTransactionAsync(ct);
            await using (var create = connection.CreateCommand())
            {
                create.CommandText = createTemp;
                await create.ExecuteNonQueryAsync(ct);
            }

            long count = 0;
            await using (var importer = await connection.BeginBinaryImportAsync(copySql, ct))
            {
                await foreach (var row in rows.WithCancellation(ct))
                {
                    await writeRow(importer, row, ct);
                    count++;
                }
                await importer.CompleteAsync(ct);
            }

            await using (var finish = connection.CreateCommand())
            {
                finish.CommandText = finishSql;
                await finish.ExecuteNonQueryAsync(ct);
            }

            await transaction.CommitAsync(ct);
            _logger.LogDebug("COPY + upsert: {Rows} строк", count);
            return count;
        }

        private static async Task WriteBomRowAsync(NpgsqlBinaryImporter importer, ErpBomMirror row, CancellationToken ct)
        {
            await importer.StartRowAsync(ct);
            await importer.WriteAsync(row.ComplId, NpgsqlDbType.Bigint, ct);
            await importer.WriteAsync(row.Article, NpgsqlDbType.Integer, ct);
            await importer.WriteAsync(row.ArticleIn, NpgsqlDbType.Integer, ct);
            if (row.Qnt.HasValue) await importer.WriteAsync(row.Qnt.Value, NpgsqlDbType.Numeric, ct);
            else await importer.WriteNullAsync(ct);
            if (row.TypeIdIn.HasValue) await importer.WriteAsync(row.TypeIdIn.Value, NpgsqlDbType.Integer, ct);
            else await importer.WriteNullAsync(ct);
            if (row.UnitIdIn.HasValue) await importer.WriteAsync(row.UnitIdIn.Value, NpgsqlDbType.Integer, ct);
            else await importer.WriteNullAsync(ct);
            await WriteTextAsync(importer, row.UnitNameIn, ct);
            if (row.PosOrder.HasValue) await importer.WriteAsync(row.PosOrder.Value, NpgsqlDbType.Integer, ct);
            else await importer.WriteNullAsync(ct);
        }

        private static async Task WriteLabourRowAsync(NpgsqlBinaryImporter importer, ErpLabourMirror row, CancellationToken ct)
        {
            await importer.StartRowAsync(ct);
            await importer.WriteAsync(row.LabourId, NpgsqlDbType.Bigint, ct);
            await importer.WriteAsync(row.Article, NpgsqlDbType.Integer, ct);
            await WriteTextAsync(importer, row.PartNumber, ct);
            await importer.WriteAsync(row.DeputyId, NpgsqlDbType.Integer, ct);
            await WriteTextAsync(importer, row.DeputyName, ct);
            if (row.OpOrder.HasValue) await importer.WriteAsync(row.OpOrder.Value, NpgsqlDbType.Integer, ct);
            else await importer.WriteNullAsync(ct);
            await WriteTextAsync(importer, row.OpName, ct);
            await WriteTextAsync(importer, row.Unit, ct);
            if (row.Labour.HasValue) await importer.WriteAsync(row.Labour.Value, NpgsqlDbType.Numeric, ct);
            else await importer.WriteNullAsync(ct);
        }

        private static async Task WriteTextAsync(NpgsqlBinaryImporter importer, string? value, CancellationToken ct)
        {
            if (value == null) await importer.WriteNullAsync(ct);
            else await importer.WriteAsync(value, NpgsqlDbType.Text, ct);
        }

        /// <summary>Обернуть список в IAsyncEnumerable (System.Linq.Async в офлайн-кэше нет).</summary>
        private static async IAsyncEnumerable<T> ToAsync<T>(IEnumerable<T> source)
        {
            foreach (var item in source)
                yield return item;
            await Task.CompletedTask;
        }
        #endregion
    }
}
