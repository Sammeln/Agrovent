using System;
using System.ComponentModel.DataAnnotations.Schema;
using AgroventInfrastructure.Entities.Components;
using AgroventInfrastructure.Entities.Release;
using AgroventInfrastructure.Enums;

namespace AgroventInfrastructure.Entities.Jobs
{
    /// <summary>
    /// Задание очереди BatchHelper. Одна таблица на все типы задач,
    /// параметры конкретной задачи — в Payload (jsonb).
    /// Не наследует BaseEntity: Id — bigint.
    /// </summary>
    [Table("Jobs")]
    public class Job
    {
        public long Id { get; set; }

        // Type и Status в БД хранятся строками — конверсия в DataContext.
        public AGR_JobType_e Type { get; set; }
        public AGR_JobStatus_e Status { get; set; } = AGR_JobStatus_e.Pending;

        /// <summary>Параметры задачи в JSON (пути, версия и т.п.). В БД — jsonb.</summary>
        public string? Payload { get; set; }

        // Версия, для которой создано задание (для чек-листа Dispatcher).
        public int? ComponentVersionId { get; set; }
        [ForeignKey(nameof(ComponentVersionId))]
        public virtual ComponentVersion? ComponentVersion { get; set; }

        // Событие выпуска, породившее задание.
        public int? ReleaseRecordId { get; set; }
        [ForeignKey(nameof(ReleaseRecordId))]
        public virtual ReleaseRecord? ReleaseRecord { get; set; }

        public int Priority { get; set; } = 100;
        public int Attempts { get; set; }
        public int MaxAttempts { get; set; } = 3;
        public string? Error { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
    }
}
