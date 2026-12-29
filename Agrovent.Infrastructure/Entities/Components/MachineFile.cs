using System;
using AgroventInfrastructure.Entities.Base;
using AgroventInfrastructure.Enums;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgroventInfrastructure.Entities.Components
{
    /// <summary>Текущее состояние одного GEO/DXF в общей папке станка.</summary>
    [Table("MachineFiles")]
    public class MachineFile : DateStampEntity
    {
        /// <summary>Исходный полный путь для отображения и обращения к файлу.</summary>
        public string Path { get; set; } = string.Empty;

        /// <summary>Нормализованный путь в верхнем регистре; уникальный ключ Windows-пути.</summary>
        public string PathKey { get; set; } = string.Empty;

        public string FileName { get; set; } = string.Empty;
        public string Extension { get; set; } = string.Empty;
        public string? PartNumber { get; set; }

        public int? ComponentId { get; set; }
        [ForeignKey(nameof(ComponentId))]
        public virtual Component? Component { get; set; }

        public int? ComponentVersionId { get; set; }
        [ForeignKey(nameof(ComponentVersionId))]
        public virtual ComponentVersion? ComponentVersion { get; set; }

        public int? ComponentFileId { get; set; }
        [ForeignKey(nameof(ComponentFileId))]
        public virtual ComponentFile? ComponentFile { get; set; }

        public bool IsPresent { get; set; } = true;
        public DateTime? FileCreatedAt { get; set; }
        public DateTime? LastWriteTime { get; set; }
        public long? FileSize { get; set; }
        public string? Hash { get; set; }

        public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
        public AGR_MachineFileEventType_e LastEventType { get; set; }
        public DateTime LastEventAt { get; set; } = DateTime.UtcNow;
        public string? LastError { get; set; }
    }
}
