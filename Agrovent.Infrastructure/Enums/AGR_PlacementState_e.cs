namespace AgroventInfrastructure.Enums
{
    /// <summary>Состояние размещения артефакта (таблица ArtifactPlacements, колонка State, хранится строкой).</summary>
    public enum AGR_PlacementState_e
    {
        Ok,         // копия совпадает с оригиналом (по хешу)
        Outdated,   // копия устарела (версия-источник артефакта не последняя выпущенная)
        Missing     // файл отсутствует в целевой папке
    }
}
