using System.Text.Json;
using Agrovent.BatchHelper.Services;
using Agrovent.DAL;
using AgroventInfrastructure.Entities.Components;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Agrovent.BatchHelper.Jobs
{
    /// <summary>
    /// Автосопоставление PartNumber (PDM) ↔ Артикул (зеркало ERP) — этап 2.6.
    ///
    /// Логика (согласовано с KN 2026-11-26):
    /// 1. Точное/нормализованное совпадение PartNumber (омоглифы, пробелы, регистр).
    /// 2. Ровно один кандидат — артикул присваивается ВСЕМ версиям компонента без артикула.
    /// 3. Несколько кандидатов (старые детали, где техпроцесс описан цепочкой
    ///    артикулов-операций: ПОКРАСКА ⊃ ПРОБИВКА ⊃ … ⊃ ВЫРУБКА ⊃ материал) —
    ///    выбирается самый глубокий артикул цепочки: тот, в чьи потомки по
    ///    ErpBomMirror не входит ни один другой кандидат (пример: 90748…90753 → 90753;
    ///    для сборок 66805 → 66806 → 66807 → 66807).
    /// 4. Не найден / неоднозначен — очередь ручного разбора ArticleMatchQueue
    ///    (SQL-скрипт 08; пока таблицы нет — задание не падает, пишет предупреждение).
    ///
    /// Payload: пусто — все компоненты с версиями без артикула; {"componentId": N} — один.
    /// </summary>
    public class MatchArticlesJobHandler : IJobHandler
    {
        private const int MaxQueueCandidates = 25;

        private readonly DataContext _context;
        private readonly ILogger<MatchArticlesJobHandler> _logger;
        private bool _queueTableMissing;

        #region CTOR
        public MatchArticlesJobHandler(DataContext context, ILogger<MatchArticlesJobHandler> logger)
        {
            _context = context;
            _logger = logger;
        }
        #endregion

        #region PROPS
        public AGR_JobType_e Type => AGR_JobType_e.MatchArticles;
        #endregion

        #region METHODS
        public async Task HandleAsync(Job job, CancellationToken ct)
        {
            var componentId = ParseComponentId(job.Payload);

            // Зеркало в память: один запрос, дальше поиск в словаре (как в add-in).
            // Архивные (50177) и без PartNumber не участвуют.
            var mirror = await _context.AvaArticles.AsNoTracking()
                .Where(a => a.PartNumber != null && a.PartNumber != "" &&
                            (a.ArchiveType == null || !a.ArchiveType.Contains("50177")))
                .Select(a => new MirrorArticle { Article = a.Article, Name = a.Name, PartNumber = a.PartNumber })
                .ToListAsync(ct);

            var byNormalizedPn = mirror
                .GroupBy(a => PartNumberNormalizer.Normalize(a.PartNumber))
                .Where(g => g.Key.Length > 0)
                .ToDictionary(g => g.Key, g => g.ToList());

            var targetsQuery = _context.Components
                .Where(c => c.Versions.Any(v => v.AvaArticleArticle == null));
            if (componentId.HasValue)
                targetsQuery = targetsQuery.Where(c => c.Id == componentId.Value);

            var targets = await targetsQuery
                .Select(c => new { c.Id, c.PartNumber })
                .ToListAsync(ct);

            _logger.LogInformation("Сопоставление: {Count} компонентов без артикула, зеркало {Mirror} артикулов",
                targets.Count, mirror.Count);

            var assigned = 0;
            var notFound = 0;
            var ambiguous = 0;

            foreach (var target in targets)
            {
                ct.ThrowIfCancellationRequested();

                var normalized = PartNumberNormalizer.Normalize(target.PartNumber);
                var candidates = normalized.Length > 0 &&
                                 byNormalizedPn.TryGetValue(normalized, out var list)
                    ? list
                    : new List<MirrorArticle>();

                int? articleToAssign = null;
                AGR_MatchQueueReason_e? queueReason = null;

                if (candidates.Count == 1)
                {
                    articleToAssign = candidates[0].Article;
                }
                else if (candidates.Count > 1)
                {
                    var terminal = await FindTerminalCandidatesAsync(candidates, ct);
                    if (terminal.Count == 1)
                        articleToAssign = terminal[0];
                    else
                        queueReason = AGR_MatchQueueReason_e.Ambiguous;
                }
                else
                {
                    queueReason = AGR_MatchQueueReason_e.NotFound;
                }

                if (articleToAssign.HasValue)
                {
                    var versionCount = await AssignArticleAsync(target.Id, articleToAssign.Value, ct);
                    assigned++;
                    _logger.LogInformation("Компонент {ComponentId} (PN {PartNumber}) -> артикул {Article} ({Versions} версий)",
                        target.Id, target.PartNumber, articleToAssign.Value, versionCount);
                }
                else
                {
                    if (queueReason == AGR_MatchQueueReason_e.NotFound) notFound++;
                    else ambiguous++;
                    await EnqueueAsync(target.Id, target.PartNumber, queueReason!.Value, candidates, ct);
                }
            }

            _logger.LogInformation(
                "Сопоставление завершено: присвоено {Assigned}, не найдено {NotFound}, неоднозначных {Ambiguous}",
                assigned, notFound, ambiguous);
        }

        /// <summary>
        /// Из кандидатов оставляет «терминальные»: те, в чьи потомки по составу
        /// не входит ни один другой кандидат (самая первая операция / реальная сборка).
        /// </summary>
        private async Task<List<int>> FindTerminalCandidatesAsync(List<MirrorArticle> candidates, CancellationToken ct)
        {
            var candidateIds = candidates.Select(c => c.Article).ToHashSet();
            var terminal = new List<int>();

            foreach (var candidate in candidates)
            {
                if (!await HasCandidateInDescendantsAsync(candidate.Article, candidateIds, ct))
                    terminal.Add(candidate.Article);
            }
            return terminal;
        }

        /// <summary>BFS по ErpBomMirror от корня: входит ли хоть один кандидат в его потомки.</summary>
        private async Task<bool> HasCandidateInDescendantsAsync(int root, HashSet<int> candidateIds, CancellationToken ct)
        {
            const int maxDepth = 100; // защита от циклов в данных ERP
            var visited = new HashSet<int> { root };
            var frontier = new List<int> { root };

            for (var depth = 0; depth < maxDepth && frontier.Count > 0; depth++)
            {
                var children = await _context.ErpBomMirror.AsNoTracking()
                    .Where(b => frontier.Contains(b.Article))
                    .Select(b => b.ArticleIn)
                    .ToListAsync(ct);

                var next = new List<int>();
                foreach (var child in children)
                {
                    if (candidateIds.Contains(child))
                        return true;
                    if (visited.Add(child))
                        next.Add(child);
                }
                frontier = next;
            }
            return false;
        }

        /// <summary>Присвоить артикул всем версиям компонента без артикула; закрыть записи очереди.</summary>
        private async Task<int> AssignArticleAsync(int componentId, int article, CancellationToken ct)
        {
            var versions = await _context.ComponentVersions
                .Where(v => v.ComponentId == componentId && v.AvaArticleArticle == null)
                .ToListAsync(ct);
            foreach (var version in versions)
                version.AvaArticleArticle = article;
            await _context.SaveChangesAsync(ct);

            await CloseQueueAsync(componentId, article, ct);
            return versions.Count;
        }

        /// <summary>Закрыть (Resolved) открытые записи очереди по компоненту.</summary>
        private async Task CloseQueueAsync(int componentId, int article, CancellationToken ct)
        {
            if (_queueTableMissing)
                return;
            try
            {
                var open = await _context.ArticleMatchQueue
                    .Where(q => q.ComponentId == componentId && q.Status == AGR_MatchQueueStatus_e.Pending)
                    .ToListAsync(ct);
                foreach (var entry in open)
                {
                    entry.Status = AGR_MatchQueueStatus_e.Resolved;
                    entry.ResolvedArticle = article;
                    entry.ResolvedAt = DateTime.UtcNow;
                }
                if (open.Count > 0)
                    await _context.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (IsMissingTable(ex))
            {
                HandleMissingQueueTable();
            }
        }

        /// <summary>Поставить компонент в очередь ручного разбора (перезаписывая прежние Pending).</summary>
        private async Task EnqueueAsync(int componentId, string? partNumber,
            AGR_MatchQueueReason_e reason, List<MirrorArticle> candidates, CancellationToken ct)
        {
            if (_queueTableMissing)
                return;
            try
            {
                var stale = await _context.ArticleMatchQueue
                    .Where(q => q.ComponentId == componentId && q.Status == AGR_MatchQueueStatus_e.Pending)
                    .ToListAsync(ct);
                _context.ArticleMatchQueue.RemoveRange(stale);

                var latestName = await _context.ComponentVersions.AsNoTracking()
                    .Where(v => v.ComponentId == componentId)
                    .OrderByDescending(v => v.Version)
                    .Select(v => v.Name)
                    .FirstOrDefaultAsync(ct);

                _context.ArticleMatchQueue.Add(new ArticleMatchQueue
                {
                    ComponentId = componentId,
                    PartNumber = partNumber,
                    Name = latestName,
                    Reason = reason,
                    Candidates = candidates.Count == 0
                        ? null
                        : JsonSerializer.Serialize(candidates.Take(MaxQueueCandidates)
                            .Select(c => new { article = c.Article, name = c.Name }))
                });
                await _context.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (IsMissingTable(ex))
            {
                HandleMissingQueueTable();
            }
        }

        // Запросы бросают голый PostgresException, SaveChanges — DbUpdateException с ним внутри.
        private static bool IsMissingTable(Exception ex)
            => ex is PostgresException { SqlState: "42P01" }
               || ex.InnerException is PostgresException { SqlState: "42P01" };

        /// <summary>Таблицы очереди ещё нет (скрипт 08 не применён): чистим контекст и работаем дальше без очереди.</summary>
        private void HandleMissingQueueTable()
        {
            if (!_queueTableMissing)
            {
                _queueTableMissing = true;
                _logger.LogWarning("Таблица ArticleMatchQueue отсутствует в БД — примените скрипт " +
                    "08_Этап2_Очередь_сопоставления.sql. До этого неразобранные компоненты " +
                    "только логируются, очередь не ведётся");
            }
            // Снимаем с трекинга записи очереди, иначе они сломают следующие SaveChanges.
            foreach (var entry in _context.ChangeTracker.Entries<ArticleMatchQueue>().ToList())
                entry.State = EntityState.Detached;
        }

        private static int? ParseComponentId(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload))
                return null;
            try
            {
                using var doc = JsonDocument.Parse(payload);
                foreach (var property in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(property.Name, "componentId", StringComparison.OrdinalIgnoreCase) &&
                        property.Value.ValueKind == JsonValueKind.Number)
                        return property.Value.GetInt32();
                }
            }
            catch (JsonException)
            {
                // Невалидный Payload трактуем как «все компоненты».
            }
            return null;
        }

        private sealed class MirrorArticle
        {
            public int Article { get; set; }
            public string? Name { get; set; }
            public string? PartNumber { get; set; }
        }
        #endregion
    }
}
