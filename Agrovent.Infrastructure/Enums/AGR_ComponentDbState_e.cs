namespace AgroventInfrastructure.Enums
{
    /// <summary>Состояние открытого файла относительно версий в хранилище.</summary>
    public enum AGR_ComponentDbState_e
    {
        Local,
        Equal,
        Obsolete,
        Updated
    }
}
