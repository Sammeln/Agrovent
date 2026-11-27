namespace AgroventInfrastructure.Enums
{
    /// <summary>Причина постановки компонента в очередь ручного разбора (таблица ArticleMatchQueue, хранится строкой).</summary>
    public enum AGR_MatchQueueReason_e
    {
        NotFound,   // в зеркале ERP нет артикула с таким PartNumber
        Ambiguous   // несколько артикулов-кандидатов, цепочка BOM не выделила однозначного
    }
}
