using Microsoft.Extensions.Options;

namespace Agrovent.Dispatcher.Services
{
    /// <summary>Неизменяемый снимок фонового индекса файлов GEO на станке.</summary>
    public sealed record MachineGeoIndexSnapshot(
        bool IsReady,
        DateTime? UpdatedAt,
        string? Error,
        IReadOnlySet<string> PartNumbers)
    {
        public static MachineGeoIndexSnapshot Empty { get; } = new(
            false, null, null, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Фоново индексирует \\192.168.10.56\pdm (или другой MachineRoot), не блокируя страницы.
    /// БД остаётся источником версий, размещений и хешей; индекс лишь находит незарегистрированные GEO.
    /// </summary>
    public sealed class MachineGeoIndexService : IHostedService
    {
        private readonly DispatcherOptions _options;
        private readonly ILogger<MachineGeoIndexService> _logger;
        private readonly SemaphoreSlim _refreshLock = new(1, 1);
        private volatile MachineGeoIndexSnapshot _snapshot = MachineGeoIndexSnapshot.Empty;
        private CancellationTokenSource? _stopping;
        private Task? _backgroundTask;
        private int _refreshing;

        #region CTOR
        public MachineGeoIndexService(IOptions<DispatcherOptions> options,
            ILogger<MachineGeoIndexService> logger)
        {
            _options = options.Value;
            _logger = logger;
        }
        #endregion

        #region PROPS
        public MachineGeoIndexSnapshot Snapshot => _snapshot;
        public bool IsRefreshing => Volatile.Read(ref _refreshing) == 1;
        #endregion

        #region METHODS
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // Первое сканирование тоже выполняем в фоне: запуск Dispatcher не ждёт SMB.
            _backgroundTask = Task.Run(() => RunAsync(_stopping.Token), CancellationToken.None);
            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            if (_stopping == null || _backgroundTask == null)
                return;
            _stopping.Cancel();
            try
            {
                await _backgroundTask.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // Штатная остановка Dispatcher.
            }
        }

        /// <summary>Принудительное обновление по кнопке; параллельные сканирования исключены.</summary>
        public async Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            await _refreshLock.WaitAsync(cancellationToken);
            Interlocked.Exchange(ref _refreshing, 1);
            try
            {
                var partNumbers = await Task.Run(() => ScanPartNumbers(), cancellationToken);
                _snapshot = new MachineGeoIndexSnapshot(true, DateTime.Now, null, partNumbers);
                _logger.LogInformation("Индекс GEO обновлён: обозначений {Count}", partNumbers.Count);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Ошибка SMB не должна обнулить последний хороший снимок или уронить страницу.
                _snapshot = _snapshot with { Error = ex.Message };
                _logger.LogWarning(ex, "Не удалось обновить индекс GEO; используется прежний снимок");
            }
            finally
            {
                Interlocked.Exchange(ref _refreshing, 0);
                _refreshLock.Release();
            }
        }

        private async Task RunAsync(CancellationToken cancellationToken)
        {
            try
            {
                await RefreshAsync(cancellationToken);
                var seconds = _options.MachineGeoIndexRefreshSeconds;
                if (seconds <= 0)
                    return;

                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, seconds)));
                while (await timer.WaitForNextTickAsync(cancellationToken))
                    await RefreshAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Штатная остановка фонового цикла.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Фоновый цикл индексации GEO остановлен");
            }
        }

        private HashSet<string> ScanPartNumbers()
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(_options.MachineRoot))
                return result;

            foreach (var path in Directory.EnumerateFiles(
                         _options.MachineRoot, "*.geo", SearchOption.TopDirectoryOnly))
            {
                var baseName = Path.GetFileNameWithoutExtension(path);
                if (string.IsNullOrWhiteSpace(baseName))
                    continue;

                // Маска PartNumber.Наименование.geo. Обозначение само может содержать точки,
                // поэтому индексируем каждый возможный префикс перед точкой.
                var dot = baseName.IndexOf('.');
                if (dot < 0)
                {
                    result.Add(baseName);
                    continue;
                }
                while (dot > 0)
                {
                    result.Add(baseName[..dot]);
                    dot = baseName.IndexOf('.', dot + 1);
                }
            }
            return result;
        }
        #endregion
    }
}
