using System;
using System.ComponentModel.DataAnnotations.Schema;
using AgroventInfrastructure.Enums;

namespace AgroventInfrastructure.Entities.Components
{
    /// <summary>
    /// Очередь ручного разбора автосопоставления PartNumber ↔ Артикул (этап 2.6).
    /// Заполняется обработчиком MatchArticles BatchHelper, разбирается в Dispatcher (этап 2.7).
    /// Таблица создаётся SQL-скриптом 08; не наследует BaseEntity: Id — bigint.
    /// </summary>
    [Table("ArticleMatchQueue")]
    public class ArticleMatchQueue
    {
        public long Id { get; set; }

        public int ComponentId { get; set; }
        [ForeignKey(nameof(ComponentId))]
        public virtual Component Component { get; set; }

        // Снимок на момент разбора (PartNumber/имя могут измениться в новых версиях).
        public string? PartNumber { get; set; }
        public string? Name { get; set; }

        // Reason и Status в БД хранятся строками — конверсия в DataContext.
        public AGR_MatchQueueReason_e Reason { get; set; }
        public AGR_MatchQueueStatus_e Status { get; set; } = AGR_MatchQueueStatus_e.Pending;

        /// <summary>Кандидаты из зеркала ERP (jsonb: [{article, name}...], до 25).</summary>
        public string? Candidates { get; set; }

        /// <summary>Артикул, назначенный при разрешении (авто или вручную).</summary>
        public int? ResolvedArticle { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? ResolvedAt { get; set; }
    }
}
