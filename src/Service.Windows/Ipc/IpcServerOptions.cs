using DeviceControl.Core.Ipc;

namespace DeviceControl.Service.Windows.Ipc;

/// <summary>
/// Bounds and test seams for <see cref="IpcServerWorker"/>.
/// </summary>
/// <remarks>
/// The defaults are the production values. <see cref="PipeName"/> and
/// <see cref="SecurityDescriptor"/> are overridable so a test can run against a private pipe
/// name and can prove that a restrictive DACL is actually enforced; production code uses
/// <see cref="Default"/>.
/// </remarks>
public sealed class IpcServerOptions
{
    /// <summary>Production options.</summary>
    public static IpcServerOptions Default { get; } = new();

    /// <summary>Pipe name, without the <c>\\.\pipe\</c> prefix.</summary>
    public string PipeName { get; init; } = IpcProtocol.PipeName;

    /// <summary>DACL applied when the pipe is created.</summary>
    internal string SecurityDescriptor { get; init; } = IpcPipeSecurity.InteractiveUserDescriptor;

    /// <summary>
    /// How long a connected client may stay silent before the connection is closed.
    /// </summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Hard budget for one operation handler.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Budget for one <c>restore</c>. A restore pass touches every recorded device and can take
    /// longer than an ordinary request; abandoning it at the normal budget would report a false
    /// timeout while the pass keeps running.
    /// </summary>
    public TimeSpan RestoreTimeout { get; init; } = TimeSpan.FromSeconds(35);

    /// <summary>
    /// Budget for one <c>action</c>. A device disable or enable is several OS calls per device
    /// (enumerate, change, read back), and several cameras may be present, so the ordinary five
    /// seconds is too tight. Expiry reports <c>Timeout</c> to the caller but does not abort the
    /// executor: stopping halfway through a device change would be worse than finishing it. The
    /// caller must treat the outcome as unknown, and the service's own record and later readback
    /// remain the truth.
    /// </summary>
    public TimeSpan ActionTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Maximum number of clients served simultaneously. Keeping a small bound prevents a rogue
    /// local process from exhausting server handles while accommodating the persistent recovery
    /// reporter, parallel <c>panic.all</c> action clients (camera, WiFi, Ethernet),
    /// <c>--restore</c>, and a spare slot.
    /// </summary>
    public int MaxConcurrentConnections { get; init; } = 6;
}
