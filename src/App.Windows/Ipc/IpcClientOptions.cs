using System.Security.Principal;
using DeviceControl.Core.Ipc;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.App.Windows.Ipc;

/// <summary>
/// Bounds and reconnect schedule for <see cref="IpcClient"/>.
/// </summary>
/// <remarks>
/// The connect and request timeouts are independent on purpose: connecting to a service that
/// is not installed costs the connect timeout, while a service that accepted the call but is
/// slow gets the request timeout instead.
/// </remarks>
public sealed class IpcClientOptions
{
    /// <summary>Production options.</summary>
    public static IpcClientOptions Default { get; } = new();

    /// <summary>Pipe name, without the <c>\\.\pipe\</c> prefix.</summary>
    public string PipeName { get; init; } = IpcProtocol.PipeName;

    /// <summary>How long a connection attempt may take before it counts as unavailable.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long one request may take, from the first byte written to the last read.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Budget for one <c>restore</c>. Putting every recorded device back can take longer than an
    /// ordinary control request; the service applies the same wider budget to this operation.
    /// </summary>
    public TimeSpan RestoreRequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Delay before the first reconnect attempt after a failure.</summary>
    public TimeSpan InitialReconnectDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Upper bound for the reconnect delay.</summary>
    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Factor the reconnect delay grows by after each consecutive failure.</summary>
    public double BackoffMultiplier { get; init; } = 2.0;

    /// <summary>
    /// Keeps the named-pipe connection open across requests. Persistent connections suit
    /// periodic heartbeats; action channels set this to <c>false</c> so each request closes
    /// its pipe immediately instead of sitting idle until the server drops it.
    /// </summary>
    public bool PersistConnection { get; init; } = true;

    /// <summary>
    /// Requires the connected pipe server to be owned by <c>NT AUTHORITY\SYSTEM</c> or
    /// <c>BUILTIN\Administrators</c>. Defaults to <c>true</c> for production; in-process tests
    /// running as an ordinary user override this explicitly.
    /// </summary>
    internal bool RequirePrivilegedServer { get; init; } = true;

    /// <summary>
    /// Test seam for resolving the pipe owner SID. Null uses
    /// <see cref="IpcClientNativeMethods.ReadPipeOwnerSid"/>.
    /// </summary>
    internal Func<SafePipeHandle, SecurityIdentifier?>? ServerOwnerResolver { get; init; }

    internal IpcClientOptions WithPersistConnection(bool persist) => new()
    {
        PipeName = PipeName,
        ConnectTimeout = ConnectTimeout,
        RequestTimeout = RequestTimeout,
        RestoreRequestTimeout = RestoreRequestTimeout,
        InitialReconnectDelay = InitialReconnectDelay,
        MaxReconnectDelay = MaxReconnectDelay,
        BackoffMultiplier = BackoffMultiplier,
        PersistConnection = persist,
        RequirePrivilegedServer = RequirePrivilegedServer,
        ServerOwnerResolver = ServerOwnerResolver,
    };
}
