using Agrovent.BatchHelper.Options;
using Agrovent.BatchHelper.Services;
using AgroventInfrastructure.Enums;
using Microsoft.Extensions.Options;
using System.Threading.Channels;

namespace Agrovent.BatchHelper.Workers
{
    /// <summary>
    /// FileWatcher общей папки GEO/DXF. События пишутся в БД, хеши вычисляет JobWorker.
    /// Автоматическая полная сверка выполняется один раз ночью после заданий AVA;
    /// при запуске и в течение дня обрабатываются только события FileWatcher.
    /// </summary>
    public sealed class MachineFileWatcherWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<MachineFileWatcherWorker> _logger;
        private readonly MachineFileWatcherOptions _options;
        private readonly PlacementOptions _placements;
        private readonly Channel<WatchEvent> _events = Channel.CreateUnbounded<WatchEvent>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        #region CTOR
        public MachineFileWatcherWorker(IServiceScopeFactory scopeFactory,
            IOptions<MachineFileWatcherOptions> options, IOptions<PlacementOptions> placements,
            ILogger<MachineFileWatcherWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _options = options.Value;
            _placements = placements.Value;
            _logger = logger;
        }
        #endregion

        #region METHODS
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_options.Enabled)
            {
                _logger.LogInformation("MachineFileWatcher отключён (MachineFileWatcher:Enabled=false)");
                return;
            }
            if (string.IsNullOrWhiteSpace(_placements.MachineRoot))
            {
                _logger.LogWarning("MachineFileWatcher не запущен: не настроен Placements:MachineRoot");
                return;
            }

            var watcherTask = RunWatcherAndEventsAsync(stoppingToken);
            var scanTask = RunFullScanLoopAsync(stoppingToken);
            await Task.WhenAll(watcherTask, scanTask);
        }

        private async Task RunWatcherAndEventsAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (!Directory.Exists(_placements.MachineRoot))
                    {
                        _logger.LogWarning("Папка станка недоступна: {Root}; повторная проверка через 30 с",
                            _placements.MachineRoot);
                        await Task.Delay(TimeSpan.FromSeconds(30), ct);
                        continue;
                    }

                    using var watcher = CreateWatcher(_placements.MachineRoot!, ct);
                    _logger.LogInformation("MachineFileWatcher запущен: {Root}; обрабатываются GEO/DXF верхнего уровня",
                        _placements.MachineRoot);
                    await ProcessEventsAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "MachineFileWatcher перезапускается после ошибки");
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                }
            }

            _logger.LogInformation("MachineFileWatcher остановлен");
        }

        private FileSystemWatcher CreateWatcher(string root, CancellationToken ct)
        {
            var watcher = new FileSystemWatcher(root, "*.*")
            {
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite
                    | NotifyFilters.CreationTime | NotifyFilters.Size
            };

            watcher.Created += (_, e) => Publish(new WatchEvent(e.FullPath, null, AGR_MachineFileEventType_e.Created));
            watcher.Changed += (_, e) => Publish(new WatchEvent(e.FullPath, null, AGR_MachineFileEventType_e.Changed));
            watcher.Deleted += (_, e) => Publish(new WatchEvent(e.FullPath, null, AGR_MachineFileEventType_e.Deleted));
            watcher.Renamed += (_, e) => PublishRename(e);
            watcher.Error += (_, e) =>
            {
                _logger.LogWarning(e.GetException(),
                    "FileWatcher сообщил об ошибке буфера/SMB; пропущенные события восстановит ночная сверка");
            };
            watcher.EnableRaisingEvents = true;
            return watcher;
        }

        private async Task ProcessEventsAsync(CancellationToken ct)
        {
            var batch = new List<WatchEvent>();
            var debounce = TimeSpan.FromSeconds(Math.Max(0, _options.EventDebounceSeconds));
            while (!ct.IsCancellationRequested)
            {
                batch.Add(await _events.Reader.ReadAsync(ct));
                if (debounce > TimeSpan.Zero)
                    await Task.Delay(debounce, ct);
                while (_events.Reader.TryRead(out var next))
                    batch.Add(next);

                foreach (var fileEvent in batch)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        using var scope = _scopeFactory.CreateScope();
                        var service = scope.ServiceProvider.GetRequiredService<MachineFileIndexService>();
                        var jobId = await service.EnqueueEventAsync(
                            fileEvent.Path, fileEvent.EventType, fileEvent.OldPath, ct);
                        _logger.LogInformation("Событие {EventType}: {Path}; задание IndexMachineFile #{JobId}",
                            fileEvent.EventType, fileEvent.Path, jobId);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Потерянное событие будет восстановлено полной сверкой.
                        _logger.LogError(ex, "Не удалось записать событие {EventType}: {Path}",
                            fileEvent.EventType, fileEvent.Path);
                    }
                }
                batch.Clear();
            }
        }

        private async Task RunFullScanLoopAsync(CancellationToken ct)
        {
            if (_options.FullScanHour < 0 || _options.FullScanHour > 23)
            {
                _logger.LogWarning("Ночная сверка GEO/DXF отключена: недопустимый FullScanHour={Hour}",
                    _options.FullScanHour);
                return;
            }

            _logger.LogInformation(
                "Автоматическая полная сверка GEO/DXF назначена на {Hour:00}:00; днём работает только FileWatcher",
                _options.FullScanHour);
            var lastAttemptDate = DateTime.MinValue;
            while (!ct.IsCancellationRequested)
            {
                var now = DateTime.Now;
                if (now.Hour == _options.FullScanHour && lastAttemptDate.Date != now.Date)
                {
                    var jobId = await EnqueueFullScanSafeAsync(ct, nightly: true);
                    if (jobId.HasValue)
                        lastAttemptDate = now.Date;
                }

                await Task.Delay(TimeSpan.FromMinutes(1), ct);
            }
        }

        private async Task<long?> EnqueueFullScanSafeAsync(CancellationToken ct, bool nightly = false)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<MachineFileIndexService>();
                var jobId = await service.EnqueueFullScanAsync(ct, nightly);
                _logger.LogInformation("Полная сверка GEO/DXF стоит в очереди: задание #{JobId}", jobId);
                return jobId;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Не удалось поставить полную сверку GEO/DXF");
                return null;
            }
        }

        private void PublishRename(RenamedEventArgs e)
        {
            var newSupported = IsSupported(e.FullPath);
            var oldSupported = IsSupported(e.OldFullPath);
            if (newSupported && oldSupported)
                Publish(new WatchEvent(e.FullPath, e.OldFullPath, AGR_MachineFileEventType_e.Renamed));
            else if (newSupported)
                Publish(new WatchEvent(e.FullPath, null, AGR_MachineFileEventType_e.Created));
            else if (oldSupported)
                Publish(new WatchEvent(e.OldFullPath, null, AGR_MachineFileEventType_e.Deleted));
        }

        private void Publish(WatchEvent fileEvent)
        {
            if (IsSupported(fileEvent.Path))
                _events.Writer.TryWrite(fileEvent);
        }

        private static bool IsSupported(string path)
        {
            var extension = Path.GetExtension(path);
            return extension.Equals(".geo", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".dxf", StringComparison.OrdinalIgnoreCase);
        }

        private sealed record WatchEvent(string Path, string? OldPath, AGR_MachineFileEventType_e EventType);
        #endregion
    }
}
