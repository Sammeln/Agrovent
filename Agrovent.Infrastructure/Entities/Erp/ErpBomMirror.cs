using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace AgroventInfrastructure.Entities.Erp
{
    /// <summary>
    /// Зеркало состава ERP (dbo.v_gdscompl_i). Полная выгрузка по расписанию —
    /// дат изменения в ERP нет (документ 05).
    /// </summary>
    [Table("ErpBomMirror")]
    public class ErpBomMirror
    {
        /// <summary>IGDSCOMPLID — id позиции состава в ERP.</summary>
        [Key]
        public long ComplId { get; set; }

        /// <summary>IGDSCLSSID — артикул родителя (узла/детали).</summary>
        public int Article { get; set; }

        /// <summary>IGDSCLSSID_IN — артикул составной части.</summary>
        public int ArticleIn { get; set; }

        /// <summary>DECQNT — количество.</summary>
        [Column(TypeName = "numeric(18,6)")]
        public decimal? Qnt { get; set; }

        /// <summary>IGDSTYPEID_IN — тип составной части (совпадает с AGR_AvaType_e: 20021 = покупная, 32 = «не покупать»).</summary>
        public int? TypeIdIn { get; set; }

        /// <summary>IGDSCLSSUNITID_IN — ЕИ составной части (id).</summary>
        public int? UnitIdIn { get; set; }

        /// <summary>VCGDSCLSSUNIT_IN — ЕИ составной части (название).</summary>
        public string? UnitNameIn { get; set; }

        /// <summary>IORDER — порядок позиции в составе.</summary>
        public int? PosOrder { get; set; }
    }
}
