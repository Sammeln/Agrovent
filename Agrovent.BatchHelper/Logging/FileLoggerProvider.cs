namespace Agrovent.BatchHelper.Logging
{
    /// <summary>
    /// Простой файловый логгер взамен Serilog (nuget.org временно недоступен с машины разработчика).
    /// Пишет в logs/batchhelper-yyyyMMdd.log рядом с exe, ротация — по дате.
    /// Уровень фильтруется стандартной секцией "Logging:LogLevel" конфигурации.
    /// </summary>
    [ProviderAlias("File")]
    public class FileLoggerProvider : ILoggerProvider
    {
        private readonly string _directory;
        private readonly object _sync = new();
        private StreamWriter? _writer;
        private string _currentDate = string.Empty;

        #region CTOR
        public FileLoggerProvider()
        {
            _directory = Path.Combine(AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(_directory);
        }
        #endregion

        #region METHODS
        public ILogger CreateLogger(string categoryName) => new FileLogger(categoryName, this);

        internal void Write(string category, LogLevel level, string message, Exception? exception)
        {
            lock (_sync)
            {
                var today = DateTime.Now.ToString("yyyyMMdd");
                if (_writer == null || _currentDate != today)
                {
                    _writer?.Dispose();
                    _currentDate = today;
                    _writer = new StreamWriter(
                        Path.Combine(_directory, $"batchhelper-{today}.log"), append: true)
                    { AutoFlush = true };
                }

                _writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {category}: {message}");
                if (exception != null)
                    _writer.WriteLine(exception);
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                _writer?.Dispose();
                _writer = null;
            }
        }
        #endregion

        private sealed class FileLogger : ILogger
        {
            private readonly string _category;
            private readonly FileLoggerProvider _provider;

            public FileLogger(string category, FileLoggerProvider provider)
            {
                _category = category;
                _provider = provider;
            }

            public IDisposable BeginScope<TState>(TState state) where TState : notnull
                => NullScope.Instance;

            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
                Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                    return;
                _provider.Write(_category, logLevel, formatter(state, exception), exception);
            }

            private sealed class NullScope : IDisposable
            {
                public static readonly NullScope Instance = new();
                public void Dispose() { }
            }
        }
    }
}
