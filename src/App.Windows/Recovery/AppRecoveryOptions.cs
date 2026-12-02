using DeviceControl.App.Windows.Ipc;

namespace DeviceControl.App.Windows.Recovery;

public sealed class AppRecoveryOptions
{
    public static AppRecoveryOptions Default { get; } = new();

    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan RecordRetryInterval { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxRecordRetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    public IpcClientOptions ClientOptions { get; init; } = IpcClientOptions.Default;
}
