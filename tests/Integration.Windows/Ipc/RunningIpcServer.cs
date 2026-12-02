using System.IO.Pipes;
using DeviceControl.Core.Ipc;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Hosting;
using DeviceControl.Service.Windows.Ipc;
using DeviceControl.Service.Windows.Logging;
using DeviceControl.Service.Windows.Recovery;

namespace DeviceControl.Integration.Windows.Ipc;

internal sealed class RunningIpcServer : IAsyncDisposable
{
    private readonly IpcServerWorker _worker;

    private RunningIpcServer(IpcServerWorker worker, RecordingLogger logger, string pipeName)
    {
        _worker = worker;
        Logger = logger;
        PipeName = pipeName;
    }

    public string PipeName { get; }

    public RecordingLogger Logger { get; }

    public static async Task<RunningIpcServer> StartAsync(
        string? securityDescriptor = null,
        TimeSpan? idleTimeout = null,
        string? pipeName = null,
        Func<RecoveryCoordinator?>? recovery = null,
        Func<IActionCommandExecutor?>? actions = null,
        TimeSpan? requestTimeout = null,
        TimeSpan? restoreTimeout = null,
        TimeSpan? actionTimeout = null,
        int? maxConcurrentConnections = null)
    {
        var name = pipeName ?? "DeviceControl.test." + Guid.NewGuid().ToString("N");
        var options = new IpcServerOptions
        {
            PipeName = name,
            SecurityDescriptor = securityDescriptor ?? IpcPipeSecurity.InteractiveUserDescriptor,
            IdleTimeout = idleTimeout ?? TimeSpan.FromSeconds(10),
            RequestTimeout = requestTimeout ?? TimeSpan.FromSeconds(5),
            RestoreTimeout = restoreTimeout ?? TimeSpan.FromSeconds(35),
            ActionTimeout = actionTimeout ?? TimeSpan.FromSeconds(10),
            MaxConcurrentConnections = maxConcurrentConnections ?? 4,
        };

        var logger = new RecordingLogger();
        var worker = new IpcServerWorker(options, recovery, actions);
        var context = new ServiceWorkerContext
        {
            Logger = logger,
            Paths = new ServicePaths(Path.GetTempPath()),
            StoppingToken = CancellationToken.None,
            Mode = ServiceMode.Interactive,
        };

        await worker.StartAsync(context, CancellationToken.None).ConfigureAwait(false);
        return new RunningIpcServer(worker, logger, name);
    }

    public async Task<NamedPipeClientStream> ConnectAsync(CancellationToken cancellationToken = default)
    {
        var client = new NamedPipeClientStream(
            ".",
            PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await _worker.StopAsync(timeout.Token).ConfigureAwait(false);
    }
}
