using AgroventInfrastructure.Enums;
using AgroventInfrastructure.Interfaces;

namespace Agrovent.ViewModels.Specification
{
    /// <summary>
    /// Общие данные строки спецификации для подбора артикулов и экспорта.
    /// Позволяет использовать эти операции как с живой моделью, так и с данными,
    /// загруженными из БД в окне подробной информации.
    /// </summary>
    public interface IAGR_SpecificationRow
    {
        string Name { get; }
        string PartNumber { get; }
        int Quantity { get; }
        AGR_ComponentType_e ComponentType { get; }
        IAGR_AvaArticleModel? AvaArticle { get; set; }
        string ArticleName { get; }
        string PartnumberOrArticle { get; }
        string? SheetMetalThickness { get; }
        string MaterialArticle { get; }
        string? MaterialName { get; }
        string PaintArticle { get; }
        string? PaintName { get; }
    }
}
