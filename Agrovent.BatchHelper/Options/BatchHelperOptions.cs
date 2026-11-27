namespace Agrovent.BatchHelper.Options
{
    /// <summary>Настройки JobWorker (секция "JobWorker" в appsettings).</summary>
    public class JobWorkerOptions
    {
        public const string SectionName = "JobWorker";

        /// <summary>Пауза между опросами, когда очередь пуста, секунд.</summary>
        public int PollIntervalSeconds { get; set; } = 5;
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
}
