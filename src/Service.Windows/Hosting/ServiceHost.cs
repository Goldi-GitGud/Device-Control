using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.Logging;

namespace DeviceControl.Service.Windows.Hosting;

public sealed class ServiceHost
{
    public const string ServiceName = "DeviceControlService";

    private readonly ServicePaths _paths;
    private readonly ServiceHostOptions _options;
    private readonly ManualResetEventSlim _stopSignal = new(false);
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<IServiceWorker> _workers = new();

    private ServiceLog? _log;
    private ServiceStatusReporter? _reporter;
    private ServiceNativeMethods.ServiceControlHandlerEx? _controlHandler;
    private ServiceNativeMethods.ServiceTableEntry[]? _serviceTable;
    private ServiceNativeMethods.ServiceMainFunction? _serviceMain;
    private int _stopRequested;
    private ServiceStopReason _stopReason = ServiceStopReason.None;
    private int _exitCode = ServiceExitCodes.Success;

    public ServiceHost(ServicePaths paths, ServiceHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(paths);

        _paths = paths;
        _options = options ?? ServiceHostOptions.Default;

        if (_options.WorkerStartTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "WorkerStartTimeout must be positive.");
        }

        if (_options.WorkerStopTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "WorkerStopTimeout must be positive.");
        }

        if (_options.StartWaitHint <= TimeSpan.Zero || _options.StopWaitHint <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Wait hints must be positive.");
        }
    }

    public int Run()
    {
        try
        {
            _log = ServiceLogFactory.Create(_paths);
        }
        catch (Exception exception)
        {
            WriteConsoleError("Could not create the service log: " + exception.GetType().Name + ": " + exception.Message);
            return ServiceExitCodes.LogInitializationFailed;
        }

        try
        {
            _log.WriteLifecycle("Service host starting; probing for the service controller.", "host.start");

            try
            {
                _paths.EnsureDirectories();
            }
            catch (Exception exception)
            {
                _log.Logger.Warning(
                    "Could not create the service data directories: " + exception.GetType().Name + ": " + exception.Message,
                    "service.paths.create_failed");
            }

            _log.WriteStartupContext(_paths, ServiceIdentity.Capture());
            if (_log.LastSinkError is { } sinkError)
            {
                WriteConsoleError("Service log sink error: " + sinkError);
            }

            return RunWithControllerOrInteractive();
        }
        catch (Exception exception)
        {
            try
            {
                _log.Logger.Error(
                    "Unhandled service host failure: " + DescribeException(exception) + ".",
                    "service.host.failed");
            }
            catch (Exception)
            {
                // Nothing left to report to.
            }

            return ServiceExitCodes.Unhandled;
        }
        finally
        {
            _stopping.Dispose();
            _stopSignal.Dispose();
            _log?.Dispose();
        }
    }

    private int RunWithControllerOrInteractive()
    {
        _serviceMain = ServiceMain;

        var table = new ServiceNativeMethods.ServiceTableEntry[2];
        table[0] = new ServiceNativeMethods.ServiceTableEntry
        {
            ServiceName = ServiceName,
            ServiceProc = Marshal.GetFunctionPointerForDelegate(_serviceMain),
        };
        table[1] = new ServiceNativeMethods.ServiceTableEntry
        {
            ServiceName = null,
            ServiceProc = IntPtr.Zero,
        };
        _serviceTable = table;

        if (!ServiceNativeMethods.StartServiceCtrlDispatcher(table))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ServiceNativeMethods.ErrorFailedServiceControllerConnect)
            {
                return RunInteractive();
            }

            _log!.Logger.Error(
                "StartServiceCtrlDispatcherW failed: " + DescribeWin32(error) + ".",
                "service.dispatcher.failed");
            return ServiceExitCodes.DispatcherFailed;
        }

        return _exitCode;
    }

    private void ServiceMain(uint argumentCount, IntPtr arguments)
    {
        _ = argumentCount;
        _ = arguments;

        try
        {
            ServiceMainCore();
        }
        catch (Exception exception)
        {
            _exitCode = ServiceExitCodes.Unhandled;
            try
            {
                _log?.Logger.Error(
                    "Unhandled exception in the service main function: " + DescribeException(exception) + ".",
                    "service.host.failed");
                _reporter?.Stopped(_exitCode, _options.StopWaitHint);
            }
            catch (Exception)
            {
                // The dispatcher is about to unwind; nothing else can be reported.
            }
        }
    }

    private void ServiceMainCore()
    {
        var log = _log!;
        log.WriteLifecycle("Service mode: started by the service control manager.", "service.mode.service");

        _controlHandler = OnControl;
        var handle = ServiceNativeMethods.RegisterServiceCtrlHandlerEx(ServiceName, _controlHandler, IntPtr.Zero);
        if (handle == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            log.Logger.Error(
                "RegisterServiceCtrlHandlerExW failed: " + DescribeWin32(error) + ".",
                "service.handler.failed");
            _exitCode = ServiceExitCodes.HandlerRegistrationFailed;
            return;
        }

        _reporter = new ServiceStatusReporter(handle, log.Logger);
        _reporter.StartPending(_options.StartWaitHint);
        log.WriteLifecycle("Service state: START_PENDING (checkpoint 1).", "service.state.start_pending");

        try
        {
            StartWorkers(ServiceMode.Service);
            _reporter.Running();
            log.WriteLifecycle(
                "Service state: RUNNING with " + _workers.Count + " worker(s).",
                "service.state.running");
        }
        catch (Exception exception)
        {
            log.Logger.Error(
                "Service startup failed: " + DescribeException(exception) + ".",
                "service.start.failed");
            _exitCode = ServiceExitCodes.StartupFailed;
            _stopReason = ServiceStopReason.StartupFailure;
            _stopping.Cancel();
            _reporter.StopPending(_options.StopWaitHint);
            StopWorkers();
            _reporter.Stopped(_exitCode, _options.StopWaitHint);
            log.WriteLifecycle(
                "Service state: STOPPED after startup failure (exit code " + _exitCode + ").",
                "service.state.stopped");
            log.Shutdown();
            return;
        }

        _stopSignal.Wait();

        _reporter.StopPending(_options.StopWaitHint);
        log.WriteLifecycle(
            "Service state: STOP_PENDING (" + DescribeStopReason() + ").",
            "service.state.stop_pending");

        StopWorkers();

        _reporter.StopPending(_options.StopWaitHint);
        _reporter.Stopped(_exitCode, _options.StopWaitHint);
        log.WriteLifecycle(
            "Service state: STOPPED (exit code " + _exitCode + ").",
            "service.state.stopped");
        log.Shutdown();
    }

    private int RunInteractive()
    {
        var log = _log!;
        log.WriteLifecycle(
            "Interactive mode: StartServiceCtrlDispatcherW returned ERROR_FAILED_SERVICE_CONTROLLER_CONNECT (1063).",
            "service.mode.interactive");
        Console.WriteLine("Device Control Service: interactive mode (no service controller). Press Ctrl+C to stop.");
        Console.CancelKeyPress += OnCancelKeyPress;

        try
        {
            StartWorkers(ServiceMode.Interactive);
            log.WriteLifecycle(
                "Interactive mode: RUNNING with " + _workers.Count + " worker(s).",
                "service.state.running");
            Console.WriteLine("Workers running: " + _workers.Count + ". Press Ctrl+C to stop.");
            _stopSignal.Wait();
        }
        catch (Exception exception)
        {
            log.Logger.Error(
                "Interactive startup failed: " + DescribeException(exception) + ".",
                "service.start.failed");
            _exitCode = ServiceExitCodes.StartupFailed;
            _stopReason = ServiceStopReason.StartupFailure;
            _stopping.Cancel();
        }
        finally
        {
            Console.CancelKeyPress -= OnCancelKeyPress;
            log.WriteLifecycle(
                "Interactive mode: STOP_PENDING (" + DescribeStopReason() + ").",
                "service.state.stop_pending");
            StopWorkers();
            log.WriteLifecycle(
                "Interactive mode: STOPPED (exit code " + _exitCode + ").",
                "service.state.stopped");
            log.Shutdown();
        }

        return _exitCode;
    }

    private void StartWorkers(ServiceMode mode)
    {
        var log = _log!;
        _workers.Clear();
        _workers.AddRange(ServiceWorkerCatalog.Discover(log.Logger));

        if (_workers.Count == 0)
        {
            log.WriteLifecycle("No service workers were discovered; the host is idle.", "service.workers.none");
            return;
        }

        var context = new ServiceWorkerContext
        {
            Logger = log.Logger,
            Paths = _paths,
            StoppingToken = _stopping.Token,
            Mode = mode,
        };

        foreach (var worker in _workers)
        {
            var name = WorkerName(worker);
            var elapsed = Stopwatch.StartNew();

            try
            {
                using var timeout = new CancellationTokenSource(_options.WorkerStartTimeout);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, timeout.Token);
                var task = worker.StartAsync(context, linked.Token);
                task.WaitAsync(_options.WorkerStartTimeout).GetAwaiter().GetResult();
                elapsed.Stop();
                log.Logger.Info(
                    "Worker started: " + name + " (" + elapsed.ElapsedMilliseconds + " ms).",
                    "service.worker.started");
            }
            catch (TimeoutException)
            {
                log.Logger.Warning(
                    "Worker start timed out after " + _options.WorkerStartTimeout.TotalSeconds + " s: " + name + "; continuing.",
                    "service.worker.start_timeout");
            }
            catch (Exception exception)
            {
                log.Logger.Error(
                    "Worker start failed: " + name + ": " + DescribeException(exception) + "; continuing.",
                    "service.worker.start_failed");
            }
        }
    }

    private void StopWorkers()
    {
        var log = _log!;

        for (var index = _workers.Count - 1; index >= 0; index--)
        {
            var worker = _workers[index];
            var name = WorkerName(worker);
            var elapsed = Stopwatch.StartNew();

            try
            {
                using var timeout = new CancellationTokenSource(_options.WorkerStopTimeout);
                var task = worker.StopAsync(timeout.Token);
                task.WaitAsync(_options.WorkerStopTimeout).GetAwaiter().GetResult();
                elapsed.Stop();
                log.Logger.Info(
                    "Worker stopped: " + name + " (" + elapsed.ElapsedMilliseconds + " ms).",
                    "service.worker.stopped");
            }
            catch (TimeoutException)
            {
                log.Logger.Warning(
                    "Worker stop timed out after " + _options.WorkerStopTimeout.TotalSeconds + " s: " + name + "; abandoning it.",
                    "service.worker.stop_timeout");
            }
            catch (OperationCanceledException)
            {
                log.Logger.Warning(
                    "Worker stop was cancelled after " + _options.WorkerStopTimeout.TotalSeconds + " s: " + name + "; abandoning it.",
                    "service.worker.stop_timeout");
            }
            catch (Exception exception)
            {
                log.Logger.Error(
                    "Worker stop failed: " + name + ": " + DescribeException(exception) + "; continuing.",
                    "service.worker.stop_failed");
            }
        }

        _workers.Clear();
    }

    private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs eventArgs)
    {
        _ = sender;
        eventArgs.Cancel = true;
        _log?.Logger.Info("Ctrl+C received; requesting a clean stop.", "service.control.ctrl_c");
        RequestStop(ServiceStopReason.ConsoleCancel);
    }

    private uint OnControl(uint control, uint eventType, IntPtr eventData, IntPtr context)
    {
        _ = eventType;
        _ = eventData;
        _ = context;

        switch (control)
        {
            case ServiceNativeMethods.ServiceControlStop:
                _log?.Logger.Info("Control STOP received.", "service.control.stop");
                RequestStop(ServiceStopReason.Stop);
                return ServiceNativeMethods.NoError;

            case ServiceNativeMethods.ServiceControlShutdown:
                _log?.Logger.Info("Control SHUTDOWN received.", "service.control.shutdown");
                RequestStop(ServiceStopReason.Shutdown);
                return ServiceNativeMethods.NoError;

            case ServiceNativeMethods.ServiceControlInterrogate:
                _log?.Logger.Debug("Control INTERROGATE received.", "service.control.interrogate");
                _reporter?.ReportCurrent();
                return ServiceNativeMethods.NoError;

            case ServiceNativeMethods.ServiceControlParamChange:
                _log?.Logger.Info(
                    "Control PARAMCHANGE received; no parameters are read, so this is a no-op.",
                    "service.control.paramchange");
                return ServiceNativeMethods.NoError;

            default:
                _log?.Logger.Debug(
                    "Unhandled control " + control + ".",
                    "service.control.unhandled");
                return ServiceNativeMethods.ErrorCallNotImplemented;
        }
    }

    private void RequestStop(ServiceStopReason reason)
    {
        if (Interlocked.Exchange(ref _stopRequested, 1) != 0)
        {
            return;
        }

        _stopReason = reason;

        try
        {
            _stopping.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Shutdown is already in progress.
        }

        _stopSignal.Set();
    }

    private string DescribeStopReason() => _stopReason switch
    {
        ServiceStopReason.Stop => "STOP control",
        ServiceStopReason.Shutdown => "SHUTDOWN control",
        ServiceStopReason.ConsoleCancel => "Ctrl+C",
        ServiceStopReason.StartupFailure => "startup failure",
        _ => "no control received",
    };

    private static string WorkerName(IServiceWorker worker)
    {
        var type = worker.GetType();
        return type.FullName ?? type.Name;
    }

    private static string DescribeException(Exception exception)
    {
        if (exception is AggregateException { InnerException: { } inner })
        {
            return inner.GetType().Name + ": " + inner.Message;
        }

        return exception.GetType().Name + ": " + exception.Message;
    }

    private static string DescribeWin32(int error)
        => new Win32Exception(error).Message + " (Win32 error " + error + ")";

    private static void WriteConsoleError(string message)
    {
        try
        {
            Console.Error.WriteLine("Device Control Service: " + message);
        }
        catch (Exception)
        {
            // No console in service mode; there is nowhere else to write.
        }
    }

    private enum ServiceStopReason
    {
        None = 0,
        Stop = 1,
        Shutdown = 2,
        ConsoleCancel = 3,
        StartupFailure = 4,
    }
}
