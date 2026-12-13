using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.Logging;

namespace DeviceControl.Service.Windows.Hosting;

public interface IServiceWorker
{
    Task StartAsync(ServiceWorkerContext context, CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);
}

public sealed class ServiceWorkerContext
{
    public required ILogger Logger { get; init; }

    public required ServicePaths Paths { get; init; }

    public required CancellationToken StoppingToken { get; init; }

    public required ServiceMode Mode { get; init; }
}

public enum ServiceMode
{
    Service = 0,

    Interactive = 1,
}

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
