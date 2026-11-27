namespace AgroventInfrastructure.Enums
{
    /// <summary>Источник зеркала ERP (таблица SyncStates, PK Source, хранится строкой).</summary>
    public enum AGR_SyncSource_e
    {
        Classifier,   // V_GDSCLSS (классификатор)
        Remainders,   // V_LINKFIXOST_NOT_GROUP (остатки)
        Bom,          // v_gdscompl_i (состав)
        Labour        // V_ClssArea (трудоёмкости)
    }
}
