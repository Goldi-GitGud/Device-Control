using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.Logging;

namespace DeviceControl.Service.Windows.Hosting;

/// <summary>
/// One long-lived unit of service work (IPC server, state owner, mic guard, recovery, ...).
/// </summary>
/// <remarks>
/// <para>
/// <b>Extension contract.</b> M2-2 through M2-5 plug in by adding a top-level public class
/// that implements this interface and has a public parameterless constructor, anywhere in
/// the <c>DeviceControl.Service.Windows</c> assembly. No file under <c>Hosting/</c> needs to
/// change: <see cref="ServiceWorkerCatalog.Discover"/> finds the class by reflection.
/// </para>
/// <para>
/// <b>Lifetime.</b> The host constructs every worker once, calls <see cref="StartAsync"/>
/// sequentially in discovery order, then calls <see cref="StopAsync"/> sequentially in
/// reverse order. A worker must not assume it is the only worker.
/// </para>
/// <para>
/// <b>Timeouts.</b> The host cancels the supplied token at the configured timeout and then
/// abandons the returned task, so both methods must observe cancellation and return
/// promptly. An abandoned stop is logged and the service still stops; the process is about
/// to exit, so a worker that ignores its token cannot hold the service open.
/// </para>
/// <para>
/// <b>Failures are isolated.</b> A constructor failure, a start failure, or a stop failure
/// is logged against the worker's type name and the remaining workers continue. A worker
/// must never throw to signal a condition the operator cannot act on; log and degrade.
/// </para>
/// </remarks>
public interface IServiceWorker
{
    /// <summary>
    /// Starts the worker. Called once, before the service reports <c>RUNNING</c>.
    /// </summary>
    /// <param name="context">Logger, paths, mode, and the token that fires when stop begins.</param>
    /// <param name="cancellationToken">
    /// Cancelled when the service starts stopping or when the start timeout expires.
    /// </param>
    /// <returns>A task that completes when the worker is ready to serve.</returns>
    Task StartAsync(ServiceWorkerContext context, CancellationToken cancellationToken);

    /// <summary>
    /// Stops the worker. Called once, in reverse discovery order, while the service reports
    /// <c>STOP_PENDING</c>.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancelled at the hard stop timeout. The host abandons the task after that timeout.
    /// </param>
    /// <returns>A task that completes when the worker has released its resources.</returns>
    Task StopAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Everything a worker needs from the host. Built once per start and shared by all workers.
/// </summary>
public sealed class ServiceWorkerContext
{
    /// <summary>The service log. Lifecycle and diagnostic entries both go through it.</summary>
    public required ILogger Logger { get; init; }

    /// <summary>The frozen per-machine paths (<c>%ProgramData%\DeviceControl</c>).</summary>
    public required ServicePaths Paths { get; init; }

    /// <summary>Fires when the service starts stopping (STOP, SHUTDOWN, or Ctrl+C).</summary>
    public required CancellationToken StoppingToken { get; init; }

    /// <summary>Whether the host was started by the SCM or by the interactive fallback.</summary>
    public required ServiceMode Mode { get; init; }
}

/// <summary>How the host was started.</summary>
public enum ServiceMode
{
    /// <summary>Started by the service control manager (session 0, LocalSystem).</summary>
    Service = 0,

    /// <summary>
    /// Started from a console because <c>StartServiceCtrlDispatcherW</c> returned
    /// <c>ERROR_FAILED_SERVICE_CONTROLLER_CONNECT</c> (1063). Ctrl+C is a clean stop.
    /// </summary>
    Interactive = 1,
}
