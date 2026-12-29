namespace AgroventInfrastructure.Enums
{
    /// <summary>Действие над GEO/DXF, зафиксированное FileWatcher или полной сверкой папки станка.</summary>
    public enum AGR_MachineFileEventType_e
    {
        Discovered,  // файл найден полной сверкой или зарегистрирован собственным экспортом
        Created,
        Changed,
        Renamed,
        Deleted
    }
}
