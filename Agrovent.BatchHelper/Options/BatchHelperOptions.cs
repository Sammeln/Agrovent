namespace Agrovent.BatchHelper.Options
{
    /// <summary>Настройки JobWorker (секция "JobWorker" в appsettings).</summary>
    public class JobWorkerOptions
    {
        public const string SectionName = "JobWorker";

        /// <summary>Пауза между опросами, когда очередь пуста, секунд.</summary>
        public int PollIntervalSeconds { get; set; } = 5;

        /// <summary>Пауза перед повтором после временной ошибки (сеть Oracle/файловое хранилище).</summary>
        public int RetryDelaySeconds { get; set; } = 30;
    }

    /// <summary>
    /// Настройки SyncWorker-планировщика (секция "SyncWorker" в appsettings).
    /// SyncWorker не синхронизирует сам — он ставит задания в очередь Jobs,
    /// выполняет их JobWorker (единый мониторинг, приоритеты, повторы).
    /// </summary>
    public class SyncWorkerOptions
    {
        public const string SectionName = "SyncWorker";

        /// <summary>Общий выключатель планировщика (ручные задания работают и при false).</summary>
        public bool Enabled { get; set; }

        /// <summary>Интервал инкремента классификатора + остатков в рабочее время, минут.</summary>
        public int IncrementIntervalMinutes { get; set; } = 10;

        /// <summary>Начало рабочего дня (час, локальное время ВМ), включительно.</summary>
        public int WorkDayStartHour { get; set; } = 7;

        /// <summary>Конец рабочего дня (час, локальное время ВМ), не включительно.</summary>
        public int WorkDayEndHour { get; set; } = 19;

        /// <summary>Час ночной полной сверки классификатора.</summary>
        public int ClassifierFullHour { get; set; } = 1;

        /// <summary>Час ночной полной сверки состава.</summary>
        public int BomFullHour { get; set; } = 2;

        /// <summary>Час ночной полной сверки трудоёмкостей.</summary>
        public int LabourFullHour { get; set; } = 3;
    }

    /// <summary>Настройки постоянного управляемого экземпляра SolidWorks.</summary>
    public class SolidWorksOptions
    {
        public const string SectionName = "SolidWorks";

        /// <summary>
        /// Полный путь к нужной версии SLDWORKS.exe. Если пусто — прежний запуск через COM ProgID,
        /// который выбирает версию SolidWorks, зарегистрированную в Windows по умолчанию.
        /// </summary>
        public string ExecutablePath { get; set; } = string.Empty;

        /// <summary>Максимальное ожидание готовности COM после запуска SLDWORKS.exe, секунд.</summary>
        public int StartupTimeoutSeconds { get; set; } = 120;

        /// <summary>На виртуальной машине оставляем окно видимым для наблюдения и диагностики.</summary>
        public bool Visible { get; set; } = true;
    }

    /// <summary>
    /// Настройки размещения артефактов (секция "Placements" в appsettings) — этап 2.4.
    /// </summary>
    public class PlacementOptions
    {
        public const string SectionName = "Placements";

        /// <summary>Корень папки производства: ProductionRoot\&lt;PartNumber&gt;\&lt;файл&gt; (конвенция add-in).</summary>
        public string ProductionRoot { get; set; } = "";

        /// <summary>
        /// Корень сетевой папки станочника (.geo/.dxf, маска «Обозначение.Наименование»).
        /// Пусто — цель Machine отключена (задания с target=Machine падают фатально до этапа 2.3).
        /// </summary>
        public string? MachineRoot { get; set; }
    }

    /// <summary>Настройки слежения за GEO/DXF и ночной полной сверки папки станка.</summary>
    public class MachineFileWatcherOptions
    {
        public const string SectionName = "MachineFileWatcher";

        public bool Enabled { get; set; } = true;

        /// <summary>Пауза перед записью пакета событий, чтобы дождаться завершения копирования.</summary>
        public int EventDebounceSeconds { get; set; } = 2;

        /// <summary>
        /// Час единственной автоматической полной сверки, локальное время ВМ.
        /// По умолчанию 04:00 — после ночных заданий AVA; днём работает только FileWatcher.
        /// </summary>
        public int FullScanHour { get; set; } = 4;
    }
}
