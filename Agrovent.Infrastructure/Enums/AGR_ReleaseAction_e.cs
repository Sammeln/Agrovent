namespace AgroventInfrastructure.Enums
{
    /// <summary>Действие выпуска версии (таблица ReleaseRecords, колонка Action, хранится строкой).</summary>
    public enum AGR_ReleaseAction_e
    {
        ExportToErp,         // выгрузка отчётов техредактора в ERP
        ExportToProduction   // экспорт чертежей/3D в папку производства
    }
}
