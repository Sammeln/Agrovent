using System;
using AgroventInfrastructure.Entities.Jobs;
using AgroventInfrastructure.Enums;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgroventInfrastructure.Entities.Components
{
    /// <summary>Журнал действий FileWatcher и полной сверки над GEO/DXF.</summary>
    [Table("MachineFileEvents")]
    public class MachineFileEvent
    {
        public long Id { get; set; }

        public int? MachineFileId { get; set; }
        [ForeignKey(nameof(MachineFileId))]
        public virtual MachineFile? MachineFile { get; set; }

        public AGR_MachineFileEventType_e EventType { get; set; }
        public string Path { get; set; } = string.Empty;
        public string? OldPath { get; set; }
        public DateTime ObservedAt { get; set; } = DateTime.UtcNow;

        public long? JobId { get; set; }
        [ForeignKey(nameof(JobId))]
        public virtual Job? Job { get; set; }

        public string? Error { get; set; }
    }
}
