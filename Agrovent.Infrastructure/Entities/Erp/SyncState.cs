using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using AgroventInfrastructure.Enums;

namespace AgroventInfrastructure.Entities.Erp
{
    /// <summary>Метка времени зеркала ERP: «данные ERP на …» для интерфейсов.</summary>
    [Table("SyncStates")]
    public class SyncState
    {
        // PK. В БД хранится строкой ('Classifier' | 'Remainders' | 'Bom' | 'Labour') — конверсия в DataContext.
        [Key]
        public AGR_SyncSource_e Source { get; set; }

        public DateTime SyncedAt { get; set; }
        public long RowsCount { get; set; }
        public long? DurationMs { get; set; }
        public string? Note { get; set; }
    }
}
