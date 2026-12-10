namespace AgroventInfrastructure.Enums
{
    public enum AGR_FileType_e
    {
        CurrentModel,      // Текущая модель
        CurrentDrawing,    // Текущий чертеж
        StorageModel,      // Модель в хранилище
        StorageDrawing,    // Чертеж в хранилище
        ProductionModel,   // Модель в производстве
        ProductionDrawing, // Чертеж в производстве
        MachineGeo,        // Сгенерированная развёртка GEO в папке станка
        MachineDxf         // Сгенерированная развёртка DXF в папке станка
    }
}
