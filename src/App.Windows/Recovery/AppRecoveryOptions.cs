using DeviceControl.App.Windows.Ipc;

namespace DeviceControl.App.Windows.Recovery;

/// <summary>
/// Timing and transport policy for the app's recovery link to the service.
/// </summary>
/// <remarks>
/// The heartbeat interval is the <c>PLAN</c> §8 value: the service treats a missing heartbeat as
/// a crash after 60 s, so ten seconds leaves room for five lost attempts. Tests shorten it and
/// point the client at a private pipe.
/// </remarks>
public sealed class AppRecoveryOptions
{
    /// <summary>Production policy.</summary>
    public static AppRecoveryOptions Default { get; } = new();

    /// <summary>How often the app proves it is alive.</summary>
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>First retry delay after a record could not be delivered.</summary>
    public TimeSpan RecordRetryInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Upper bound for the record retry delay.</summary>
    public TimeSpan MaxRecordRetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Pipe name, timeouts and backoff for the service connection.</summary>
    public IpcClientOptions ClientOptions { get; init; } = IpcClientOptions.Default;
}
