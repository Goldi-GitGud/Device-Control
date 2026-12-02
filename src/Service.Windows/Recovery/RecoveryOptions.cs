namespace DeviceControl.Service.Windows.Recovery;

public sealed class RecoveryOptions
{
    public static RecoveryOptions Default { get; } = new();

    public TimeSpan WatchdogTimeout { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan BootGrace { get; init; } = TimeSpan.FromSeconds(120);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan RetryInterval { get; init; } = TimeSpan.FromSeconds(30);

    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
