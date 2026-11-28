using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Hosting;
using DeviceControl.Service.Windows.Recovery;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.Service.Windows.Ipc;

/// <summary>
/// Serves the frozen IPC contract on a local named pipe.
/// </summary>
/// <remarks>
/// <para>
/// <b>Bounded concurrent connections.</b> The worker serves up to
/// <see cref="IpcServerOptions.MaxConcurrentConnections"/> clients simultaneously while keeping
/// one extra pipe instance listening at all times so the pipe name is never unowned. One
/// persistent client (such as the tray heartbeat loop or a misbehaving local process) cannot
/// starve <c>--restore</c> or parallel privileged actions.
/// </para>
/// <para>
/// <b>The DACL is attached at creation.</b> A listening pipe can be connected before
/// <c>ConnectNamedPipe</c> runs, so applying the DACL afterwards would leave a window.
/// </para>
/// <para>
/// <b>Fail closed.</b> A caller whose process or token cannot be read is refused, and a
/// caller without the <c>INTERACTIVE</c> logon SID is refused even if the DACL let it
/// connect. Both are logged. Identity is resolved again for every request (decision 8) and
/// must still match the process that opened the connection.
/// </para>
/// </remarks>
public sealed class IpcServerWorker : IServiceWorker
{
    private const int MinConcurrentConnections = 1;
    private const int MaxConcurrentConnectionsLimit = 16;

    private const string PipePrefix = @"\\.\pipe\";

    private readonly IpcServerOptions _options;
    private readonly Func<RecoveryCoordinator?>? _recovery;
    private readonly Func<IActionCommandExecutor?>? _actions;
    private readonly SemaphoreSlim _connectionSlots;
    private readonly object _activeGate = new();
    private readonly HashSet<Task> _activeConnections = new();
    private readonly CancellationTokenSource _stop = new();
    private ILogger? _logger;
    private IpcRequestRouter? _router;
    private Task? _loop;

    /// <summary>Creates the production worker. Discovered by <c>ServiceWorkerCatalog</c>.</summary>
    public IpcServerWorker()
        : this(IpcServerOptions.Default)
    {
    }

    /// <summary>Creates a worker with explicit options; used by tests.</summary>
    /// <param name="options">Pipe name, DACL and timeouts.</param>
    /// <param name="recovery">
    /// Recovery coordinator resolver, or null for the process-wide one.
    /// </param>
    /// <param name="actions">
    /// Action executor resolver, or null for the process-wide one.
    /// </param>
    public IpcServerWorker(
        IpcServerOptions options,
        Func<RecoveryCoordinator?>? recovery = null,
        Func<IActionCommandExecutor?>? actions = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _recovery = recovery;
        _actions = actions;

        if (string.IsNullOrWhiteSpace(_options.PipeName))
        {
            throw new ArgumentException("PipeName must not be blank.", nameof(options));
        }

        if (_options.IdleTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "IdleTimeout must be positive.");
        }

        if (_options.RequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "RequestTimeout must be positive.");
        }

        if (_options.MaxConcurrentConnections is < MinConcurrentConnections or > MaxConcurrentConnectionsLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "MaxConcurrentConnections must be between "
                    + MinConcurrentConnections + " and " + MaxConcurrentConnectionsLimit + ".");
        }

        _connectionSlots = new SemaphoreSlim(
            _options.MaxConcurrentConnections,
            _options.MaxConcurrentConnections);
    }

    /// <summary>
    /// The pipe mode used for every instance. Internal so a test can assert that the
    /// remote-client flag is present.
    /// </summary>
    internal static uint BuildPipeMode() =>
        IpcNativeMethods.PipeTypeByte
        | IpcNativeMethods.PipeReadModeByte
        | IpcNativeMethods.PipeWait
        | IpcNativeMethods.PipeRejectRemoteClients;

    /// <inheritdoc />
    public Task StartAsync(ServiceWorkerContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        _ = cancellationToken;

        if (_loop is not null)
        {
            throw new InvalidOperationException("The IPC worker is already started.");
        }

        _logger = context.Logger;
        _router = new IpcRequestRouter(
            context.Logger,
            Environment.ProcessId,
            DateTimeOffset.UtcNow,
            _recovery,
            _actions);

        // Create the first instance synchronously: a squatted or unusable name must fail the
        // start and be visible in the log, not surface on the first client.
        var first = CreatePipe(firstInstance: true);
        _loop = RunAsync(first, _stop.Token);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        var loop = _loop;
        if (loop is null)
        {
            return;
        }

        _stop.Cancel();
        try
        {
            await loop.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The host abandons a worker that will not stop inside its own budget.
        }
        finally
        {
            _loop = null;
        }
    }

    /// <summary>
    /// Replaces a listening pipe instance that failed before accept completed, keeping the pipe
    /// name continuously owned whenever another instance slot is available.
    /// </summary>
    private NamedPipeServerStream ReplaceBrokenPipe(NamedPipeServerStream broken)
    {
        try
        {
            // Create the replacement before disposing the broken instance so the pipe name stays owned.
            var replacement = CreatePipe(firstInstance: false);
            broken.Dispose();
            return replacement;
        }
        catch (Win32Exception)
        {
            broken.Dispose();
            return CreatePipe(firstInstance: false);
        }
    }

    private async Task RunAsync(NamedPipeServerStream first, CancellationToken stop)
    {
        // Never run the accept loop inline on the caller's thread.
        await Task.Yield();

        var logger = _logger!;
        var current = first;
        try
        {
            logger.Info("IPC listening on " + PipePrefix + _options.PipeName + ".", "ipc.listening");

            while (!stop.IsCancellationRequested)
            {
                await _connectionSlots.WaitAsync(stop).ConfigureAwait(false);
                var slotAcquired = true;

                try
                {
                    try
                    {
                        await current.WaitForConnectionAsync(stop).ConfigureAwait(false);
                    }
                    catch (IOException exception) when (!stop.IsCancellationRequested)
                    {
                        logger.Warning(
                            "IPC client disconnected before accept completed; replacing listening pipe instance ("
                                + exception.Message + ").",
                            "ipc.accept.aborted");
                        current = ReplaceBrokenPipe(current);
                        continue;
                    }

                    // Create the replacement before handing this instance off so the pipe name is
                    // never unowned while all slots are active.
                    var next = CreatePipe(firstInstance: false);
                    var accepted = current;
                    current = next;
                    slotAcquired = false;

                    TrackConnection(accepted, stop);
                }
                finally
                {
                    if (slotAcquired)
                    {
                        _connectionSlots.Release();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Expected on stop.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.Error(
                "IPC listener stopped and will refuse every request until the service restarts: "
                    + exception.GetType().Name + ": " + exception.Message,
                "ipc.listener.failed");
        }
        finally
        {
            current.Dispose();

            Task[] remaining;
            lock (_activeGate)
            {
                remaining = [.. _activeConnections];
            }

            if (remaining.Length > 0)
            {
                try
                {
                    await Task.WhenAll(remaining).ConfigureAwait(false);
                }
                catch
                {
                    // Individual connection tasks handle and log their own failures.
                }
            }
        }
    }

    private void TrackConnection(NamedPipeServerStream pipe, CancellationToken stop)
    {
        var task = ServeConnectionAsync(pipe, stop);
        lock (_activeGate)
        {
            _activeConnections.Add(task);
        }

        _ = task.ContinueWith(
            static (completed, state) =>
            {
                var owner = (IpcServerWorker)state!;
                lock (owner._activeGate)
                {
                    owner._activeConnections.Remove(completed);
                }
            },
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task ServeConnectionAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        await Task.Yield();
        try
        {
            await HandleConnectionAsync(pipe, stop).ConfigureAwait(false);
        }
        finally
        {
            // Dispose before releasing the slot so CreateNamedPipe never observes
            // MaxConcurrentConnections + 1 live handles.
            pipe.Dispose();
            _connectionSlots.Release();
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        var logger = _logger!;

        PipeCallerIdentity identity;
        try
        {
            identity = PipeCallerResolver.Resolve(pipe.SafePipeHandle);
        }
        catch (Exception exception) when (exception is Win32Exception or ArgumentException or InvalidOperationException)
        {
            logger.Warning(
                "IPC connection refused: the caller could not be identified (" + exception.Message + ").",
                "ipc.caller.unknown");
            return;
        }

        if (!identity.IsInteractive)
        {
            logger.Warning(
                "IPC connection refused: " + identity.Describe() + " does not hold the INTERACTIVE logon SID.",
                "ipc.caller.denied");
            return;
        }

        logger.Debug("IPC client connected: " + identity.Describe() + ".", "ipc.client.connected");

        try
        {
            while (!stop.IsCancellationRequested)
            {
                IpcFrameReadResult read;
                try
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    idle.CancelAfter(_options.IdleTimeout);
                    read = await IpcStreamFraming.ReadAsync(pipe, idle.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                {
                    logger.Debug(
                        "IPC client idle for " + _options.IdleTimeout.TotalSeconds + " s; closing.",
                        "ipc.client.idle");
                    return;
                }

                if (read.IsEndOfStream)
                {
                    return;
                }

                if (read.IsFatal)
                {
                    logger.Warning("IPC frame refused: " + read.Error!.Message, "ipc.frame.fatal");
                    await TryWriteFailureAsync(pipe, read.CorrelationId, read.Error, stop).ConfigureAwait(false);
                    return;
                }

                var decoded = read.Decoded!;
                if (!decoded.IsSuccess)
                {
                    logger.Warning("IPC request refused: " + decoded.Error!.Message, "ipc.request.refused");
                    await TryWriteFailureAsync(pipe, decoded.CorrelationId, decoded.Error, stop).ConfigureAwait(false);

                    if (decoded.Error.Code == IpcErrorCode.ProtocolMismatch)
                    {
                        return;
                    }

                    continue;
                }

                var request = decoded.Envelope!;

                // Decision 8 asks for a per-request identity, not a per-connection one. The
                // cost is four cheap syscalls, and it means a caller that disappears before
                // its request is served is refused instead of answered.
                var caller = ResolveRequestCaller(pipe, identity);
                if (caller is null)
                {
                    return;
                }

                var response = await RouteAsync(request, caller, stop).ConfigureAwait(false);
                await IpcStreamFraming.WriteAsync(pipe, response, stop).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Expected on stop.
        }
        catch (IOException)
        {
            // The client vanished mid-frame or mid-write. That is its right; carry on.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.Warning(
                "IPC connection failed: " + exception.GetType().Name + ": " + exception.Message,
                "ipc.client.failed");
        }
    }

    /// <summary>
    /// Re-resolves the caller for one request and proves it is the same caller that opened the
    /// connection.
    /// </summary>
    /// <remarks>
    /// Returns null after logging when the caller cannot be identified or no longer matches.
    /// The caller then closes the connection: a request from a process this server cannot
    /// name is not served, even on an already-accepted connection.
    /// </remarks>
    private PipeCallerIdentity? ResolveRequestCaller(
        NamedPipeServerStream pipe,
        PipeCallerIdentity connectionIdentity)
    {
        PipeCallerIdentity current;
        try
        {
            current = PipeCallerResolver.Resolve(pipe.SafePipeHandle);
        }
        catch (Exception exception) when (exception is Win32Exception or ArgumentException or InvalidOperationException)
        {
            _logger!.Warning(
                "IPC request refused: the caller could no longer be identified (" + exception.Message + ").",
                "ipc.caller.unknown");
            return null;
        }

        if (!current.IsInteractive
            || current.ProcessId != connectionIdentity.ProcessId
            || current.Sid != connectionIdentity.Sid)
        {
            _logger!.Warning(
                "IPC request refused: the caller identity changed mid-connection ("
                    + current.Describe() + " was " + connectionIdentity.Describe() + ").",
                "ipc.caller.denied");
            return null;
        }

        return current;
    }

    private async ValueTask<IpcEnvelope> RouteAsync(
        IpcEnvelope request,
        PipeCallerIdentity identity,
        CancellationToken stop)
    {
        var budget = string.Equals(request.Operation, IpcOperations.Restore, StringComparison.Ordinal)
            ? _options.RestoreTimeout
            : string.Equals(request.Operation, IpcOperations.Action, StringComparison.Ordinal)
                ? _options.ActionTimeout
                : _options.RequestTimeout;

        try
        {
            return await _router!
                .RouteAsync(request, identity, stop)
                .AsTask()
                .WaitAsync(budget, stop)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger!.Warning(
                "IPC operation " + request.Operation + " exceeded " + budget.TotalSeconds
                    + " s for " + identity.Describe() + ".",
                "ipc.request.timeout");
            return IpcMessages.Failure(request, IpcErrorCode.Timeout, "The operation did not finish in time.");
        }
    }

    private async Task TryWriteFailureAsync(
        NamedPipeServerStream pipe,
        string? correlationId,
        IpcError error,
        CancellationToken stop)
    {
        if (correlationId is null)
        {
            // Nothing the caller could match against a pending request; closing is clearer
            // than an error with an invented id.
            return;
        }

        try
        {
            var response = IpcMessages.Failure(
                correlationId,
                null,
                error.Code,
                error.Message,
                error.Detail);
            await IpcStreamFraming.WriteAsync(pipe, response, stop).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or OperationCanceledException)
        {
            // The caller is gone, or the envelope cannot be written. The connection closes.
        }
    }

    private NamedPipeServerStream CreatePipe(bool firstInstance)
    {
        if (!IpcNativeMethods.ConvertStringSecurityDescriptorToSecurityDescriptor(
                _options.SecurityDescriptor,
                IpcNativeMethods.SddlRevision1,
                out var descriptor,
                out _))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not build the pipe security descriptor.");
        }

        try
        {
            var attributes = new IpcNativeMethods.SecurityAttributes
            {
                Length = (uint)Marshal.SizeOf<IpcNativeMethods.SecurityAttributes>(),
                SecurityDescriptor = descriptor,
                InheritHandle = 0,
            };

            var openMode = IpcNativeMethods.PipeAccessDuplex | IpcNativeMethods.FileFlagOverlapped;
            if (firstInstance)
            {
                openMode |= IpcNativeMethods.FileFlagFirstPipeInstance;
            }

            var handle = IpcNativeMethods.CreateNamedPipe(
                PipePrefix + _options.PipeName,
                openMode,
                BuildPipeMode(),
                (uint)(_options.MaxConcurrentConnections + 1),
                IpcProtocol.MaxFrameBytes,
                IpcProtocol.MaxFrameBytes,
                0,
                ref attributes);

            if (handle == IpcNativeMethods.InvalidHandleValue)
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Could not create the IPC pipe " + _options.PipeName + ".");
            }

            var safeHandle = new SafePipeHandle(handle, ownsHandle: true);
            try
            {
                return new NamedPipeServerStream(
                    PipeDirection.InOut,
                    isAsync: true,
                    isConnected: false,
                    safeHandle);
            }
            catch
            {
                safeHandle.Dispose();
                throw;
            }
        }
        finally
        {
            _ = IpcNativeMethods.LocalFree(descriptor);
        }
    }
}
