namespace Agrovent.Dispatcher.Services
{
    /// <summary>Настройки Dispatcher (секция "Dispatcher" в appsettings).</summary>
    public class DispatcherOptions
    {
        public const string SectionName = "Dispatcher";

        /// <summary>Сколько компонентов показывать за раз на вкладке «Компоненты».</summary>
        public int ComponentsPageSize { get; set; } = 100;

        /// <summary>Сколько изделий показывать за раз на вкладке «Изделия».</summary>
        public int ProductsPageSize { get; set; } = 100;

        /// <summary>Сколько последних заданий показывать на вкладке «Задания».</summary>
        public int JobsTake { get; set; } = 100;

        /// <summary>Период автообновления вкладки «Задания», секунд (0 — выключено).</summary>
        public int JobsAutoRefreshSeconds { get; set; } = 10;

        /// <summary>Зеркало ERP считается устаревшим, если SyncedAt старше этого числа часов.</summary>
        public double SyncStaleHours { get; set; } = 26;

        /// <summary>Папка станка, в которой фоновый индекс ищет PartNumber.*.geo.</summary>
        public string MachineRoot { get; set; } = string.Empty;

        /// <summary>Период фонового обновления индекса GEO, секунд; 0 — только запуск и ручная кнопка.</summary>
        public int MachineGeoIndexRefreshSeconds { get; set; } = 60;
    }
}
