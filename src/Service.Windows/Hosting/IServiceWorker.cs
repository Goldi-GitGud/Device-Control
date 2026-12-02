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
