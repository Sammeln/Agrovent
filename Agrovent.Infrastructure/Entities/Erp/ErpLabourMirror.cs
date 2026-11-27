using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgroventInfrastructure.Entities.Erp
{
    /// <summary>
    /// Зеркало трудоёмкостей ERP (dbo.V_ClssArea). Полная выгрузка по расписанию.
    /// Связь с PDM: PartNumber = Components.PartNumber, DeputyId = Workstations.AvaId.
    /// </summary>
    [Table("ErpLabourMirror")]
    public class ErpLabourMirror
    {
        /// <summary>ILABOURID — id записи трудоёмкости в ERP.</summary>
        [Key]
        public long LabourId { get; set; }

        /// <summary>IGDSCLSSID — артикул производимой комплектующей.</summary>
        public int Article { get; set; }

        /// <summary>VCSHIPPERCODE — PartNumber/Обозначение.</summary>
        public string? PartNumber { get; set; }

        /// <summary>IDEPUTYID — участок (id).</summary>
        public int DeputyId { get; set; }

        /// <summary>VCDEPUTYNAME — участок (название).</summary>
        public string? DeputyName { get; set; }

        /// <summary>IORDER — порядок операции.</summary>
        public int? OpOrder { get; set; }

        /// <summary>VCNAME — наименование операции.</summary>
        public string? OpName { get; set; }

        /// <summary>VCUNIT — единица измерения трудоёмкости (время).</summary>
        public string? Unit { get; set; }

        /// <summary>DECLABOURVIEW — значение трудоёмкости.</summary>
        [Column(TypeName = "numeric(18,6)")]
        public decimal? Labour { get; set; }
    }
}
