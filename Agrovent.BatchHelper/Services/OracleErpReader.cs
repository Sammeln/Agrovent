using System.Runtime.CompilerServices;
using AgroventInfrastructure.Entities.Components;
using AgroventInfrastructure.Entities.Erp;
using Oracle.ManagedDataAccess.Client;

namespace Agrovent.BatchHelper.Services
{
    /// <summary>
    /// Чтение зеркалируемых данных из Oracle (AVA ERP). Scoped: одно задание — одно подключение.
    /// Правила (документ 05, разделы 1–2): только нужные столбцы, без SELECT *, без ORDER BY,
    /// числовые поля с явным CAST (в «сырых» числах встречаются значения, ломающие ODP.NET).
    /// </summary>
    public class OracleErpReader : IDisposable
    {
        private readonly string _connectionString;
        private OracleConnection? _connection;

        #region CTOR
        public OracleErpReader(IConfiguration configuration)
        {
            _connectionString = configuration.GetConnectionString("OracleConnection")
                ?? throw new InvalidOperationException(
                    "Не задана строка подключения OracleConnection (appsettings.Local.json или " +
                    "переменная окружения ConnectionStrings__OracleConnection)");
        }
        #endregion

        #region METHODS
        public void Dispose()
        {
            _connection?.Dispose();
        }

        /// <summary>Служебная запись AVA не участвует ни в курсоре, ни в выгрузке классификатора.</summary>
        public const int IgnoredServiceArticle = 858220;

        /// <summary>Максимальный рабочий артикул без служебной записи 858220.</summary>
        public async Task<int> GetClassifierMaxIdAsync(CancellationToken ct)
        {
            await EnsureConnectionAsync(ct);
            await using var command = _connection!.CreateCommand();
            command.CommandText = "SELECT MAX(IGDSCLSSID) FROM dbo.V_GDSCLSS WHERE IGDSCLSSID <> :ignoredArticle";
            command.Parameters.Add(new OracleParameter("ignoredArticle", IgnoredServiceArticle));
            var result = await command.ExecuteScalarAsync(ct);
            return result == null || result is DBNull ? 0 : Convert.ToInt32(result);
        }

        /// <summary>
        /// Классификатор V_GDSCLSS потоком без служебного артикула 858220.
        /// newerThan == null — полная выгрузка, иначе только артикулы с IGDSCLSSID &gt; newerThan.
        /// </summary>
        public async IAsyncEnumerable<AvaArticleModel> ReadClassifierAsync(
            int? newerThan, [EnumeratorCancellation] CancellationToken ct)
        {
            await EnsureConnectionAsync(ct);
            await using var command = _connection!.CreateCommand();
            command.CommandText =
                "SELECT IGDSCLSSID, VCGDSCLSS, VCGDSTYPE, VCSHIPPERCODE, VCBRANDNAME, VCSUPPLIERNAME_MAN, " +
                "VCGDSCLSSUNIT, VCGDSCLSSUNIT_COMPL, CAST(ITYPEVALUEID_ARCH AS VARCHAR2(100)) " +
                "FROM dbo.V_GDSCLSS WHERE IGDSCLSSID <> :ignoredArticle" +
                (newerThan.HasValue ? " AND IGDSCLSSID > :newerThan" : "");
            command.Parameters.Add(new OracleParameter("ignoredArticle", IgnoredServiceArticle));
            if (newerThan.HasValue)
                command.Parameters.Add(new OracleParameter("newerThan", newerThan.Value));

            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                yield return new AvaArticleModel
                {
                    Article = Convert.ToInt32(reader.GetValue(0)),
                    Name = GetStringOrNull(reader, 1),
                    Type = GetStringOrNull(reader, 2),
                    PartNumber = GetStringOrNull(reader, 3),
                    Brand = GetStringOrNull(reader, 4),
                    Company = GetStringOrNull(reader, 5),
                    MainUOM = GetStringOrNull(reader, 6),
                    SecondaryUOM = GetStringOrNull(reader, 7),
                    ArchiveType = GetStringOrNull(reader, 8)
                };
            }
        }

        /// <summary>Остатки: артикул + суммарное количество (фильтры iViewFixOstId = 3, iDocumentTypeId = 1).</summary>
        public async IAsyncEnumerable<KeyValuePair<int, decimal?>> ReadRemaindersAsync(
            [EnumeratorCancellation] CancellationToken ct)
        {
            await EnsureConnectionAsync(ct);
            await using var command = _connection!.CreateCommand();
            command.CommandText =
                "SELECT t1.IGDSCLSSID, SUM(CAST(t2.decQntView AS NUMBER(18,6))) " +
                "FROM dbo.V_GDSCLSS t1 " +
                "JOIN dbo.V_LINKFIXOST_NOT_GROUP t2 ON t1.IGDSCLSSID = t2.IGDSCLSSID " +
                "WHERE t2.iViewFixOstId = 3 AND t2.iDocumentTypeId = 1 " +
                "GROUP BY t1.IGDSCLSSID";

            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                yield return new KeyValuePair<int, decimal?>(
                    Convert.ToInt32(reader.GetValue(0)),
                    reader.IsDBNull(1) ? null : reader.GetDecimal(1));
            }
        }

        /// <summary>Состав v_gdscompl_i потоком. article == null — полная выгрузка, иначе строки одного родителя.</summary>
        public async IAsyncEnumerable<ErpBomMirror> ReadBomAsync(
            int? article, [EnumeratorCancellation] CancellationToken ct)
        {
            await EnsureConnectionAsync(ct);
            await using var command = _connection!.CreateCommand();
            command.CommandText =
                "SELECT IGDSCOMPLID, IGDSCLSSID, IGDSCLSSID_IN, CAST(DECQNT AS NUMBER(18,6)), " +
                "IGDSTYPEID_IN, IGDSCLSSUNITID_IN, VCGDSCLSSUNIT_IN, IORDER " +
                "FROM dbo.v_gdscompl_i" +
                (article.HasValue ? " WHERE IGDSCLSSID = :article" : "");
            if (article.HasValue)
                command.Parameters.Add(new OracleParameter("article", article.Value));

            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                yield return new ErpBomMirror
                {
                    ComplId = Convert.ToInt64(reader.GetValue(0)),
                    Article = Convert.ToInt32(reader.GetValue(1)),
                    ArticleIn = Convert.ToInt32(reader.GetValue(2)),
                    Qnt = reader.IsDBNull(3) ? null : reader.GetDecimal(3),
                    TypeIdIn = reader.IsDBNull(4) ? null : Convert.ToInt32(reader.GetValue(4)),
                    UnitIdIn = reader.IsDBNull(5) ? null : Convert.ToInt32(reader.GetValue(5)),
                    UnitNameIn = GetStringOrNull(reader, 6),
                    PosOrder = reader.IsDBNull(7) ? null : Convert.ToInt32(reader.GetValue(7))
                };
            }
        }

        /// <summary>Трудоёмкости V_ClssArea потоком. article == null — полная выгрузка, иначе один артикул.</summary>
        public async IAsyncEnumerable<ErpLabourMirror> ReadLabourAsync(
            int? article, [EnumeratorCancellation] CancellationToken ct)
        {
            await EnsureConnectionAsync(ct);
            await using var command = _connection!.CreateCommand();
            command.CommandText =
                "SELECT ILABOURID, IGDSCLSSID, VCSHIPPERCODE, IDEPUTYID, VCDEPUTYNAME, IORDER, VCNAME, VCUNIT, " +
                "CAST(DECLABOURVIEW AS NUMBER(18,6)) " +
                "FROM dbo.V_ClssArea" +
                (article.HasValue ? " WHERE IGDSCLSSID = :article" : "");
            if (article.HasValue)
                command.Parameters.Add(new OracleParameter("article", article.Value));

            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                yield return new ErpLabourMirror
                {
                    LabourId = Convert.ToInt64(reader.GetValue(0)),
                    Article = Convert.ToInt32(reader.GetValue(1)),
                    PartNumber = GetStringOrNull(reader, 2),
                    DeputyId = Convert.ToInt32(reader.GetValue(3)),
                    DeputyName = GetStringOrNull(reader, 4),
                    OpOrder = reader.IsDBNull(5) ? null : Convert.ToInt32(reader.GetValue(5)),
                    OpName = GetStringOrNull(reader, 6),
                    Unit = GetStringOrNull(reader, 7),
                    Labour = reader.IsDBNull(8) ? null : reader.GetDecimal(8)
                };
            }
        }

        private async Task EnsureConnectionAsync(CancellationToken ct)
        {
            if (_connection == null)
            {
                _connection = new OracleConnection(_connectionString);
                await _connection.OpenAsync(ct);
            }
        }

        private static string? GetStringOrNull(System.Data.Common.DbDataReader reader, int index)
            => reader.IsDBNull(index) ? null : reader.GetString(index);
        #endregion
    }
}
