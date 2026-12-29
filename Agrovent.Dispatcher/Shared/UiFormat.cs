namespace Agrovent.Dispatcher.Shared
{
    /// <summary>Форматирование дат/времени для UI (из UTC в локальное время машины).</summary>
    public static class UiFormat
    {
        public static string DateTime(DateTime? value)
            => value == null ? "—" : ToLocal(value.Value).ToString("dd.MM.yyyy HH:mm:ss");

        /// <summary>Дата сохранения файла в карточке компонента, без секунд.</summary>
        public static string FileDateTime(DateTime? value)
            => value == null ? "—" : ToLocal(value.Value).ToString("dd.MM.yyyy H:mm");

        public static string DurationMs(long? ms)
        {
            if (ms == null) return "—";
            var ts = TimeSpan.FromMilliseconds(ms.Value);
            return ts.TotalMinutes >= 1 ? $"{ts.TotalMinutes:0.0} мин" : $"{ts.TotalSeconds:0.0} с";
        }

        private static DateTime ToLocal(DateTime value)
            => value.Kind == DateTimeKind.Utc ? value.ToLocalTime() : value;
    }
}
