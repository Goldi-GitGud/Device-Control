using DeviceControl.Core.Actions;
using DeviceControl.Core.Recovery;
using DeviceControl.Core.State;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Actions.Camera;
using DeviceControl.Service.Windows.Actions.Network;
using DeviceControl.Service.Windows.Hosting;

namespace DeviceControl.Service.Windows.Recovery;

public sealed class RecoveryWorker : IServiceWorker
{
    private CancellationTokenSource? _linked;
    private Task? _loop;
    private RecoveryCoordinator? _coordinator;
    private DeviceActionExecutor? _executor;

    public async Task StartAsync(ServiceWorkerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_coordinator is not null)
        {
            throw new InvalidOperationException("The recovery worker is already started.");
        }

        // Best effort: the installer creates this directory with the production ACL, and a
        // console run on a never-installed machine should still produce a usable state path.
        try
        {
            context.Paths.EnsureDirectories();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            context.Logger.Warning(
                "Recovery could not create the state directory: " + exception.Message,
                "recovery.directory_failed");
        }

        var store = new StateStore(context.Paths.StateFilePath, context.Logger);
        var restorers = WindowsRestorerRegistry.CreateDefault();

        // Camera and physical network adapters (WiFi/Ethernet) require LocalSystem hardware control.
        // Their restorers are registered here next to the controllers the action handlers use.
        var camera = new CameraDeviceController(context.Logger);
        restorers.Register(new CameraDeviceRestorer(camera));

        var network = new NetworkAdapterController(context.Logger);
        restorers.Register(NetworkDeviceRestorer.ForWifi(network));
        restorers.Register(NetworkDeviceRestorer.ForEthernet(network));

        var engine = new RestoreEngine(store, restorers, context.Logger);
        var coordinator = new RecoveryCoordinator(
            store,
            engine,
            context.Logger,
            processWatcher: WindowsClientProcessWatcher.Instance);

        _coordinator = coordinator;
        RecoveryServices.Bind(coordinator);

        try
        {
            await coordinator.InitializeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A load failure is reported by the store and must not stop the service: the
            // coordinator refuses writes and keeps the file for a person to repair.
            context.Logger.Error(
                "Recovery initialization failed: " + exception.GetType().Name + ": "
                    + exception.Message,
                "recovery.initialization_failed");
        }

        // Published only after the coordinator has read its file: an action that arrives during
        // startup is answered Unavailable rather than failing halfway through a record.
        var executor = new DeviceActionExecutor(
            new CameraDeviceActionHandler(camera, coordinator, context.Logger),
            new NetworkDeviceActionHandler(network, coordinator, context.Logger),
            context.Logger);

        _executor = executor;
        ActionServices.Bind(executor);

        _linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            context.StoppingToken);
        _loop = Task.Run(() => coordinator.RunAsync(_linked.Token), CancellationToken.None);

        context.Logger.Info(
            "Recovery worker started; watchdog " + coordinator.Options.WatchdogTimeout.TotalSeconds
                + "s, boot grace " + coordinator.Options.BootGrace.TotalSeconds + "s.",
            "recovery.started");
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var linked = Interlocked.Exchange(ref _linked, null);
        linked?.Cancel();

        var loop = Interlocked.Exchange(ref _loop, null);
        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The host abandons a slow stop; the process is about to exit.
            }
            catch (Exception)
            {
                // A watchdog loop that failed must not block service shutdown.
            }
        }

        linked?.Dispose();

        var executor = Interlocked.Exchange(ref _executor, null);
        if (executor is not null)
        {
            ActionServices.Release(executor);
        }

        var coordinator = Interlocked.Exchange(ref _coordinator, null);
        if (coordinator is not null)
        {
            RecoveryServices.Release(coordinator);
            coordinator.Dispose();
        }
    }
}
