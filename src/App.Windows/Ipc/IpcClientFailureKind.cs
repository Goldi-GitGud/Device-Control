using DeviceControl.Core.Ipc;

namespace DeviceControl.App.Windows.Ipc;

/// <summary>
/// Why an <see cref="IpcClient"/> call produced no service answer.
/// </summary>
/// <remarks>
/// These are failures of the link, not answers from the service. A service that answers with
/// an <see cref="IpcError"/> is an answered call, even when the answer is a refusal.
/// </remarks>
public enum IpcClientFailureKind
{
    /// <summary>The service is not reachable, or reconnecting is still backing off.</summary>
    Unavailable = 1,

    /// <summary>The call did not finish inside <see cref="IpcClientOptions.RequestTimeout"/>.</summary>
    Timeout = 2,

    /// <summary>The pipe broke mid-call, or the service closed the connection.</summary>
    Transport = 3,

    /// <summary>The reply could not be read, or did not answer this request.</summary>
    Protocol = 4,
}
