namespace AgroventInfrastructure.Enums
{
    /// <summary>Тип задания BatchHelper (таблица Jobs, колонка Type, хранится строкой).</summary>
    public enum AGR_JobType_e
    {
        ConvertDrawing,    // SLDDRW -> PDF/DXF
        ConvertModel,      // 3D -> STEP/IGES
        ConvertGlb,        // STEP -> GLB (OpenCascade)
        WriteGeo,          // запись .geo развертки
        UpdatePlacement,   // копирование артефакта в целевую папку (производство/станок)
        SyncClassifier,    // зеркало классификатора ERP
        SyncBom,           // зеркало состава (v_gdscompl_i)
        SyncLabour,        // зеркало трудоёмкостей (V_ClssArea)
        MatchArticles,     // автосопоставление Partnumber <-> Артикул
        Test,              // тестовое задание (приёмка каркаса 2.2): пишет Payload в лог, завершает Done
        SyncRemainders,    // зеркало остатков ERP (V_LINKFIXOST_NOT_GROUP -> AvaArticles.Count)
        VerifyPlacements,  // сверка ArtifactPlacements с диском: пропал -> Missing, хеш не сошёлся -> Outdated, совпал -> Ok
        IndexMachineFile,  // событие FileWatcher: хеш GEO/DXF, зеркало и Placement
        SyncMachineFiles   // полная сверка папки станка с зеркалом GEO/DXF
    }
}
