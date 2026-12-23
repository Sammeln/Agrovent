using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Agrovent.BatchHelper.Options;
using Microsoft.Extensions.Options;
using SolidWorks.Interop.sldworks;
using Xarial.XCad.SolidWorks;

namespace Agrovent.BatchHelper.Services
{
    /// <summary>
    /// Единый управляемый экземпляр SolidWorks для BatchHelper. Все COM-вызовы выполняются
    /// последовательно на одном выделенном STA-потоке; процесс живёт между заданиями.
    /// Процесс создаётся при первом SW-задании либо используется уже запущенный по настроенному пути.
    /// </summary>
    public sealed class SolidWorksSessionService : IHostedService
    {
        private readonly BlockingCollection<WorkItem> _queue = new();
        private readonly ILogger<SolidWorksSessionService> _logger;
        private readonly SolidWorksOptions _options;
        private readonly Thread _thread;
        private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private ISwApplication? _xCadApplication;
        private ISldWorks? _application;
        private bool _ownsApplicationProcess;

        #region CTOR
        public SolidWorksSessionService(IOptions<SolidWorksOptions> options,
            ILogger<SolidWorksSessionService> logger)
        {
            _options = options.Value;
            _logger = logger;
            _thread = new Thread(ThreadMain)
            {
                Name = "Agrovent SolidWorks STA",
                IsBackground = true
            };
            _thread.SetApartmentState(ApartmentState.STA);
        }
        #endregion

        #region METHODS
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _thread.Start();
            _logger.LogInformation("SolidWorksSession: STA-поток запущен; процесс SolidWorks будет создан при первом SW-задании");
            return Task.CompletedTask;
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            _queue.CompleteAdding();
            await _stopped.Task.WaitAsync(cancellationToken);
        }

        public async Task<T> RunAsync<T>(Func<ISwApplication, T> action, CancellationToken ct)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            var item = new WorkItem(application => action(application), ct);
            _queue.Add(item, ct);
            // После начала синхронного COM-вызова отмена невозможна: дожидаемся его завершения,
            // чтобы задание не вернулось в очередь, пока прежний экспорт ещё пишет файлы.
            return (T)await item.Completion.Task;
        }

        private void ThreadMain()
        {
            try
            {
                foreach (var item in _queue.GetConsumingEnumerable())
                    Execute(item);
            }
            catch (Exception ex)
            {
                _logger.LogCritical(ex, "SolidWorksSession: критический сбой STA-потока");
            }
            finally
            {
                CloseApplication();
                _stopped.TrySetResult();
            }
        }

        private void Execute(WorkItem item)
        {
            if (item.CancellationToken.IsCancellationRequested)
            {
                item.Completion.TrySetCanceled(item.CancellationToken);
                return;
            }

            try
            {
                var application = EnsureApplication();
                item.Completion.TrySetResult(item.Action(application));
            }
            catch (COMException ex)
            {
                _logger.LogError(ex, "SolidWorksSession: COM-сбой 0x{HResult:X8}; управляемый процесс будет пересоздан при следующем задании", ex.HResult);
                item.Completion.TrySetException(ex);
                CloseApplication();
            }
            catch (Exception ex)
            {
                item.Completion.TrySetException(ex);
            }
        }

        private ISwApplication EnsureApplication()
        {
            if (_application != null && _xCadApplication != null)
                return _xCadApplication;

            if (!string.IsNullOrWhiteSpace(_options.ExecutablePath))
            {
                _application = StartConfiguredApplication(_options.ExecutablePath);
            }
            else
            {
                // Совместимость для ВМ: без явного пути сохраняется прежнее поведение.
                var type = Type.GetTypeFromProgID("SldWorks.Application")
                    ?? throw new InvalidOperationException("SolidWorks не установлен или COM ProgID не зарегистрирован");
                _application = Activator.CreateInstance(type) as ISldWorks
                    ?? throw new InvalidOperationException("Не удалось создать управляемый экземпляр SolidWorks");
                _ownsApplicationProcess = true;
            }

            _application.Visible = _options.Visible;
            _xCadApplication ??= SwApplicationFactory.FromPointer(_application);
            _logger.LogInformation(
                "SolidWorksSession: экземпляр готов, Version={Version}, PID={ProcessId}, Visible={Visible}, OwnsProcess={OwnsProcess}",
                _application.RevisionNumber(), _application.GetProcessID(), _options.Visible, _ownsApplicationProcess);
            return _xCadApplication;
        }

        private ISldWorks StartConfiguredApplication(string executablePath)
        {
            var fullPath = Path.GetFullPath(executablePath);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("Не найден настроенный SLDWORKS.exe", fullPath);

            // После временной COM-ошибки процесс мог остаться открытым. Повторный Process.Start
            // вызывает предупреждение SolidWorks, поэтому сначала ищем именно настроенную версию.
            var process = FindExistingApplicationProcess(fullPath);
            var ownsProcess = process == null;
            if (process == null)
            {
                process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = fullPath,
                    WorkingDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty,
                    UseShellExecute = true
                }) ?? throw new InvalidOperationException($"Windows не вернула процесс после запуска {fullPath}");
                _logger.LogInformation("SolidWorksSession: запущен SLDWORKS.exe, PID={ProcessId}", process.Id);
            }
            else
            {
                _logger.LogInformation(
                    "SolidWorksSession: нужный SLDWORKS.exe уже запущен, подключаемся без нового процесса, PID={ProcessId}",
                    process.Id);
            }

            using (process)
            {
                var timeoutSeconds = Math.Max(10, _options.StartupTimeoutSeconds);
                var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
                Exception? lastConnectionError = null;
                while (DateTime.UtcNow < deadline)
                {
                    if (process.HasExited)
                        throw new InvalidOperationException(
                            $"SolidWorks завершился до подключения COM, ExitCode={process.ExitCode}: {fullPath}");

                    try
                    {
                        // xCAD использует моникер SolidWorks_PID_<PID>, а не общий ProgID:
                        // так подключаемся именно к найденному или запущенному процессу.
                        var xCadApplication = SwApplicationFactory.FromProcess(process);
                        var application = xCadApplication.Sw;
                        var actualProcessId = application.GetProcessID();
                        if (actualProcessId != process.Id)
                        {
                            if (Marshal.IsComObject(application))
                                Marshal.FinalReleaseComObject(application);
                            throw new InvalidOperationException(
                                $"xCAD вернул другой процесс SolidWorks: ожидался PID={process.Id}, получен PID={actualProcessId}");
                        }

                        _xCadApplication = xCadApplication;
                        _ownsApplicationProcess = ownsProcess;
                        return application;
                    }
                    catch (Exception ex)
                    {
                        // FromProcess выбрасывает System.Exception, пока моникер ещё не появился в ROT.
                        // Это нормально во время запуска; сохраняем последнюю ошибку для диагностики.
                        if (lastConnectionError == null)
                            _logger.LogDebug(ex, "SolidWorksSession: xCAD пока не подключился к PID={ProcessId}", process.Id);
                        lastConnectionError = ex;
                    }

                    Thread.Sleep(500);
                }

                throw new TimeoutException(
                    $"xCAD FromProcess не смог подключиться к SolidWorks PID={process.Id} за {timeoutSeconds} с: {fullPath}. " +
                    $"Последняя ошибка: {lastConnectionError?.Message ?? "моникер процесса не найден"}",
                    lastConnectionError);
            }
        }

        private static System.Diagnostics.Process? FindExistingApplicationProcess(string fullPath)
        {
            System.Diagnostics.Process? found = null;
            foreach (var process in System.Diagnostics.Process.GetProcessesByName("SLDWORKS"))
            {
                try
                {
                    if (found == null && string.Equals(process.MainModule?.FileName, fullPath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        found = process;
                        continue;
                    }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
                    or InvalidOperationException or NotSupportedException)
                {
                    // Процесс мог завершиться во время перечисления — пропускаем его.
                }
                process.Dispose();
            }
            return found;
        }

        private void CloseApplication()
        {
            if (_application == null)
                return;

            var application = _application;
            var ownsProcess = _ownsApplicationProcess;
            // Держим обёртку xCAD всё время жизни COM-объекта. Её Dispose/Close здесь не вызываем:
            // в xCAD 0.8.3 оба метода приводят к ExitApp даже после FromProcess.
            _xCadApplication = null;
            _application = null;
            _ownsApplicationProcess = false;

            // К уже открытому пользователем процессу только подключаемся: закрывать его нельзя.
            if (ownsProcess)
            {
                try { application.ExitApp(); }
                catch (Exception ex) { _logger.LogWarning(ex, "SolidWorksSession: не удалось штатно закрыть SolidWorks"); }
            }
            try
            {
                if (Marshal.IsComObject(application))
                    Marshal.FinalReleaseComObject(application);
            }
            catch (Exception ex) { _logger.LogDebug(ex, "SolidWorksSession: освобождение COM-объекта завершилось с ошибкой"); }
        }

        private sealed class WorkItem
        {
            public WorkItem(Func<ISwApplication, object?> action, CancellationToken cancellationToken)
            {
                Action = action;
                CancellationToken = cancellationToken;
            }

            public Func<ISwApplication, object?> Action { get; }
            public CancellationToken CancellationToken { get; }
            public TaskCompletionSource<object?> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        #endregion
    }
}
