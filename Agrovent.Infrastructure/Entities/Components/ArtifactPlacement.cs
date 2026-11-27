using System;
using System.ComponentModel.DataAnnotations.Schema;
using AgroventInfrastructure.Entities.Base;
using AgroventInfrastructure.Enums;

namespace AgroventInfrastructure.Entities.Components
{
    /// <summary>
    /// Размещение артефакта: куда скопирован файл версии (папка производства / станочника)
    /// и в каком состоянии копия. Оригинал — ComponentFile, здесь — его копии у потребителей.
    /// </summary>
    [Table("ArtifactPlacements")]
    public class ArtifactPlacement : DateStampEntity
    {
        public int ComponentFileId { get; set; }
        [ForeignKey(nameof(ComponentFileId))]
        public virtual ComponentFile ComponentFile { get; set; } = null!;

        // Target и State в БД хранятся строками — конверсия в DataContext.
        public AGR_PlacementTarget_e Target { get; set; }

        /// <summary>Полный путь копии.</summary>
        public string Path { get; set; } = string.Empty;

        /// <summary>Хеш копии при последней записи/проверке.</summary>
        public string? Hash { get; set; }

        public AGR_PlacementState_e State { get; set; } = AGR_PlacementState_e.Ok;
        public DateTime? VerifiedAt { get; set; }
    }
}
