using System.Text.Json;
using Agrovent.DAL;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;

namespace Agrovent.Dispatcher.Services
{
    /// <summary>Кандидат из зеркала ERP (jsonb ArticleMatchQueue.Candidates: [{"article":N,"name":"..."}]).</summary>
    public class MatchQueueCandidate
    {
        public int Article { get; set; }
        public string? Name { get; set; }
    }

    /// <summary>Строка вкладки разбора артикулов.</summary>
    public class MatchQueueRow
    {
        public long Id { get; set; }
        public int ComponentId { get; set; }
        public string? PartNumber { get; set; }
        public string? Name { get; set; }
        public AGR_MatchQueueReason_e Reason { get; set; }
        public DateTime CreatedAt { get; set; }
        public List<MatchQueueCandidate> Candidates { get; set; } = new();
    }

    /// <summary>
    /// Ручной разбор очереди автосопоставления PartNumber ↔ Артикул (этап 2.7,
    /// очередь наполняется MatchArticlesJobHandler — этап 2.6).
    /// Назначение повторяет правило обработчика: артикул присваивается ВСЕМ версиям
    /// компонента без артикула, все открытые записи очереди по компоненту закрываются.
    /// </summary>
    public class MatchQueueService
    {
        private readonly IDbContextFactory<DataContext> _factory;

        #region CTOR
        public MatchQueueService(IDbContextFactory<DataContext> factory)
        {
            _factory = factory;
        }
        #endregion

        #region METHODS
        /// <summary>Открытые записи очереди (Pending), новые сверху.</summary>
        public async Task<List<MatchQueueRow>> GetPendingAsync(CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var entries = await db.ArticleMatchQueue.AsNoTracking()
                .Where(q => q.Status == AGR_MatchQueueStatus_e.Pending)
                .OrderByDescending(q => q.CreatedAt)
                .ToListAsync(ct);

            return entries.Select(q => new MatchQueueRow
            {
                Id = q.Id,
                ComponentId = q.ComponentId,
                PartNumber = q.PartNumber,
                Name = q.Name,
                Reason = q.Reason,
                CreatedAt = q.CreatedAt,
                Candidates = ParseCandidates(q.Candidates)
            }).ToList();
        }

        /// <summary>
        /// Назначить артикул компоненту (всем версиям без артикула) и закрыть записи очереди.
        /// Артикул проверяется по зеркалу ERP. Возвращает число обновлённых версий.
        /// </summary>
        public async Task<int> ResolveAsync(long queueId, int article, CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);

            var entry = await db.ArticleMatchQueue
                .FirstOrDefaultAsync(q => q.Id == queueId && q.Status == AGR_MatchQueueStatus_e.Pending, ct);
            if (entry == null)
                throw new InvalidOperationException("Запись очереди уже разобрана или не существует.");

            var exists = await db.AvaArticles.AnyAsync(a => a.Article == article, ct);
            if (!exists)
                throw new InvalidOperationException($"Артикул {article} не найден в зеркале ERP (проверьте номер или обновите классификатор).");

            // Как в MatchArticlesJobHandler: всем версиям компонента без артикула.
            var versions = await db.ComponentVersions
                .Where(v => v.ComponentId == entry.ComponentId && v.AvaArticleArticle == null)
                .ToListAsync(ct);
            foreach (var version in versions)
                version.AvaArticleArticle = article;

            // Закрываем все открытые записи по компоненту (могла остаться прежняя Pending).
            var open = await db.ArticleMatchQueue
                .Where(q => q.ComponentId == entry.ComponentId && q.Status == AGR_MatchQueueStatus_e.Pending)
                .ToListAsync(ct);
            foreach (var q in open)
            {
                q.Status = AGR_MatchQueueStatus_e.Resolved;
                q.ResolvedArticle = article;
                q.ResolvedAt = DateTime.UtcNow;
            }

            await db.SaveChangesAsync(ct);
            return versions.Count;
        }

        /// <summary>Сознательно оставить без артикула (Status=Ignored).</summary>
        public async Task IgnoreAsync(long queueId, CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            var entry = await db.ArticleMatchQueue
                .FirstOrDefaultAsync(q => q.Id == queueId && q.Status == AGR_MatchQueueStatus_e.Pending, ct);
            if (entry == null)
                throw new InvalidOperationException("Запись очереди уже разобрана или не существует.");
            entry.Status = AGR_MatchQueueStatus_e.Ignored;
            entry.ResolvedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        /// <summary>Имя артикула из зеркала (для сообщения после назначения).</summary>
        public async Task<string?> GetArticleNameAsync(int article, CancellationToken ct = default)
        {
            await using var db = await _factory.CreateDbContextAsync(ct);
            return await db.AvaArticles.AsNoTracking()
                .Where(a => a.Article == article)
                .Select(a => a.Name)
                .FirstOrDefaultAsync(ct);
        }

        private static List<MatchQueueCandidate> ParseCandidates(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new List<MatchQueueCandidate>();
            try
            {
                return JsonSerializer.Deserialize<List<MatchQueueCandidate>>(json,
                           new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                       ?? new List<MatchQueueCandidate>();
            }
            catch (JsonException)
            {
                return new List<MatchQueueCandidate>();
            }
        }
        #endregion
    }
}
