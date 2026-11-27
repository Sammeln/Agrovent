namespace AgroventInfrastructure.Enums
{
    /// <summary>Целевая папка размещения артефакта (таблица ArtifactPlacements, колонка Target, хранится строкой).</summary>
    public enum AGR_PlacementTarget_e
    {
        Production,   // папка производства (подпапки по обозначению)
        Machine       // сетевая папка станочника (.geo/.dxf)
    }
}
