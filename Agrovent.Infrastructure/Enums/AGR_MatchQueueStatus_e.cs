namespace AgroventInfrastructure.Enums
{
    /// <summary>Статус записи очереди ручного разбора (таблица ArticleMatchQueue, хранится строкой).</summary>
    public enum AGR_MatchQueueStatus_e
    {
        Pending,    // ждёт ручного разбора (Dispatcher, этап 2.7)
        Resolved,   // артикул назначен (автоматически или вручную)
        Ignored     // сознательно оставлено без артикула
    }
}
