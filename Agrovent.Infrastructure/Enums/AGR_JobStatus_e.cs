namespace AgroventInfrastructure.Enums
{
    /// <summary>Статус задания BatchHelper (таблица Jobs, колонка Status, хранится строкой).</summary>
    public enum AGR_JobStatus_e
    {
        Pending,
        Running,
        Done,
        Failed
    }
}
