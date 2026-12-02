namespace DeviceControl.Core.Actions;

public sealed record ActionDispatcherOptions
{
    public TimeSpan DefaultTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan L2Timeout { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan PanicTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan RepeatGuardWindow { get; init; } = TimeSpan.FromMilliseconds(300);

    public TimeSpan TimeoutFor(ActionLayer layer)
        => layer == ActionLayer.L2Device ? L2Timeout : DefaultTimeout;
}
