namespace DeviceControl.Service.Windows.Hosting;

public sealed class ServiceHostOptions
{
    public static ServiceHostOptions Default { get; } = new();

    public TimeSpan WorkerStartTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan WorkerStopTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan StartWaitHint { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan StopWaitHint { get; init; } = TimeSpan.FromSeconds(30);
}

public static class ServiceExitCodes
{
    public const int Success = 0;

    public const int Unhandled = 1;

    public const int DispatcherFailed = 2;

    public const int HandlerRegistrationFailed = 3;

    public const int StartupFailed = 4;

    public const int LogInitializationFailed = 5;
}
