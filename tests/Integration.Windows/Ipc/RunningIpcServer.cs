using System.IO.Pipes;
using DeviceControl.Core.Ipc;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Hosting;
using DeviceControl.Service.Windows.Ipc;
using DeviceControl.Service.Windows.Logging;
using DeviceControl.Service.Windows.Recovery;

namespace DeviceControl.Integration.Windows.Ipc;

/// <summary>
/// Starts a real <see cref="IpcServerWorker"/> on a unique pipe name for one test and stops
/// it on disposal.
/// </summary>
/// <remarks>
/// The pipe name is unique per instance because xunit runs test classes in parallel: two
/// workers sharing <c>DeviceControl.v1</c> would fight over the pipe name and turn every test
/// into a race. The DACL is the production one unless a test deliberately restricts it.
/// </remarks>
internal sealed class RunningIpcServer : IAsyncDisposable
{
    private readonly IpcServerWorker _worker;

    private RunningIpcServer(IpcServerWorker worker, RecordingLogger logger, string pipeName)
    {
        _worker = worker;
        Logger = logger;
        PipeName = pipeName;
    }

    /// <summary>Name the test client must connect to, without the <c>\\.\pipe\</c> prefix.</summary>
    public string PipeName { get; }

    /// <summary>Everything the worker logged, for refusal assertions.</summary>
    public RecordingLogger Logger { get; }

    /// <summary>Starts a worker.</summary>
    /// <param name="securityDescriptor">DACL to attach, or null for the production one.</param>
    /// <param name="idleTimeout">Per-read idle deadline, or null for a test-friendly default.</param>
    /// <param name="pipeName">Explicit name, or null for a unique one.</param>
    /// <param name="recovery">
    /// Recovery coordinator to route <c>record</c>/<c>heartbeat</c>/<c>restore</c> to, or null to
    /// use the process-wide instance (which is absent in a test process).
    /// </param>
    /// <param name="actions">
    /// Action executor to route <c>action</c> to, or null for the process-wide one (absent in a
    /// test process).
    /// </param>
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

    /// <summary>Opens a client connection, failing the test if the server never accepts it.</summary>
    /// <exception cref="TimeoutException">The server did not accept the connection in time.</exception>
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

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await _worker.StopAsync(timeout.Token).ConfigureAwait(false);
    }
}
