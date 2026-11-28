using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Actions.Camera;
using DeviceControl.Service.Windows.Actions.Network;
using DeviceControl.Service.Windows.Hosting;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Recovery;

/// <summary>
/// Starts the service's recovery coordinator and its watchdog.
/// </summary>
/// <remarks>
/// <para>
/// Discovered by <see cref="ServiceWorkerCatalog"/> like any other worker: a public class with a
/// parameterless constructor, no edit to the host. It owns the state store, the restore engine
/// and the watchdog loop; the IPC worker reads the published coordinator per request.
/// </para>
/// <para>
/// <b>Stopping does not restore.</b> A service stop is a reboot or an update, not the app
/// exiting: the record must survive so boot restore can act on it. Only an explicit restore, a
/// lost heartbeat, or a boot grace that expires removes a record.
/// </para>
/// </remarks>
public sealed class RecoveryWorker : IServiceWorker
{
    private CancellationTokenSource? _linked;
    private Task? _loop;
    private RecoveryCoordinator? _coordinator;
    private DeviceActionExecutor? _executor;

    /// <inheritdoc />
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
        var restorers = RestorerRegistry.CreateDefault();

        // Camera and physical network adapters (WiFi/Ethernet) are the privileged L2 families.
        // Their restorers are registered here next to the controllers the action handlers use.
        var camera = new CameraDeviceController(context.Logger);
        restorers.Register(new CameraDeviceRestorer(camera));

        var network = new NetworkAdapterController(context.Logger);
        restorers.Register(NetworkDeviceRestorer.ForWifi(network));
        restorers.Register(NetworkDeviceRestorer.ForEthernet(network));

        var engine = new RestoreEngine(store, restorers, context.Logger);
        var coordinator = new RecoveryCoordinator(store, engine, context.Logger);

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

    /// <inheritdoc />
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
        }
    }
}
