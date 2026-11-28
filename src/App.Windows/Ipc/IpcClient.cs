using System.ComponentModel;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;

namespace DeviceControl.App.Windows.Ipc;

/// <summary>
/// The app's client for the frozen service IPC contract.
/// </summary>
/// <remarks>
/// <para>
/// <b>One request at a time.</b> The wire has no multiplexing and the service answers frames
/// in order, so a semaphore serialises calls on the single connection. Correlation ids are
/// still checked, because a reply that does not match the request it claims to answer must
/// never be handed to the caller.
/// </para>
/// <para>
/// <b>Failures are values, not exceptions.</b> A service that is not installed is an
/// ordinary situation for the tray, not a crash: <see cref="RequestAsync"/> returns an
/// <see cref="IpcClientResult"/> whose <see cref="IpcClientResult.Failure"/> says why. Only a
/// programmer error (an operation outside the allowlist, a call after dispose) throws.
/// </para>
/// <para>
/// <b>Backoff gates reconnection, it does not retry.</b> After a failure the connection is
/// closed and the next attempt is deferred with exponential backoff, capped by
/// <see cref="IpcClientOptions.MaxReconnectDelay"/>. Calls made while the delay is running
/// return <see cref="IpcClientFailureKind.Unavailable"/> immediately instead of hammering a
/// service that is down. A request is never replayed automatically: <c>restore</c> and
/// <c>reset</c> are not idempotent, so only the caller may decide to try again.
/// </para>
/// <para>
/// <b>A call that times out closes the connection.</b> A late answer would otherwise be read
/// as the answer to the next request, which is worse than reconnecting.
/// </para>
/// </remarks>
public sealed class IpcClient : IAsyncDisposable
{
    private const string PipePrefix = @"\\.\pipe\";

    private readonly IpcClientOptions _options;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private TimeSpan _backoff;
    private DateTimeOffset _nextAttemptUtc;
    private int _disposed;

    /// <summary>Creates a client.</summary>
    /// <param name="options">Pipe name, timeouts and reconnect schedule.</param>
    /// <param name="logger">The app log.</param>
    /// <param name="timeProvider">Clock for the backoff gate; defaults to the system clock.</param>
    /// <exception cref="ArgumentException">An option is out of range.</exception>
    public IpcClient(IpcClientOptions options, ILogger logger, TimeProvider? timeProvider = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = timeProvider ?? TimeProvider.System;
        Validate(_options);
    }

    /// <summary>The options this client was built with.</summary>
    public IpcClientOptions Options => _options;

    /// <summary>Current backoff delay; zero before the first failure.</summary>
    internal TimeSpan ReconnectDelay => _backoff;

    /// <summary>Earliest time a reconnect may be attempted; default before the first failure.</summary>
    internal DateTimeOffset NextAttemptUtc => _nextAttemptUtc;

    /// <summary>Asks the service for its identity and liveness.</summary>
    /// <param name="cancellationToken">Caller cancellation.</param>
    public ValueTask<IpcClientResult> StatusAsync(CancellationToken cancellationToken) =>
        RequestAsync(IpcOperations.Status, payload: null, cancellationToken);

    /// <summary>Performs one request, connecting or reconnecting first when needed.</summary>
    /// <param name="operation">An allowlisted operation name.</param>
    /// <param name="payload">
    /// Operation-specific body, or null when the operation takes none. The element must own
    /// its data; an element pointing at a disposed <see cref="JsonDocument"/> cannot be sent.
    /// </param>
    /// <param name="cancellationToken">Caller cancellation.</param>
    /// <param name="requestTimeout">
    /// Budget for this call, or null for <see cref="IpcClientOptions.RequestTimeout"/>. Restore
    /// passes its own wider budget through here.
    /// </param>
    /// <exception cref="ArgumentException">The operation is not in the frozen allowlist.</exception>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> fired.</exception>
    public async ValueTask<IpcClientResult> RequestAsync(
        string operation,
        JsonElement? payload,
        CancellationToken cancellationToken,
        TimeSpan? requestTimeout = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (!IpcOperations.IsAllowed(operation))
        {
            throw new ArgumentException(
                "The operation is not in the frozen IPC allowlist.", nameof(operation));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var reused = _pipe is not null;
            if (reused && !_pipe!.IsConnected)
            {
                Disconnect();
                reused = false;
            }

            var connectFailure = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            if (connectFailure is not null)
            {
                return connectFailure;
            }

            // Capture once: DisposeAsync may clear the field from another thread even
            // though this call holds the gate.
            var pipe = _pipe;
            if (pipe is null)
            {
                return IpcClientResult.Failed(
                    IpcClientFailureKind.Unavailable,
                    "The client was disposed during the call.");
            }

            var effectiveTimeout = requestTimeout ?? _options.RequestTimeout;
            var outcome = await TransactAsync(
                    pipe,
                    operation,
                    payload,
                    effectiveTimeout,
                    cancellationToken,
                    allowStaleRetry: reused)
                .ConfigureAwait(false);

            if (outcome.IsStale)
            {
                _logger.Debug("IPC connection was closed while idle; reconnecting.", "ipc.client.stale_reconnect");
                Disconnect();

                var reconnectFailure = await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
                if (reconnectFailure is not null)
                {
                    return reconnectFailure;
                }

                pipe = _pipe;
                if (pipe is null)
                {
                    return IpcClientResult.Failed(
                        IpcClientFailureKind.Unavailable,
                        "The client was disposed during the call.");
                }

                outcome = await TransactAsync(
                        pipe,
                        operation,
                        payload,
                        effectiveTimeout,
                        cancellationToken,
                        allowStaleRetry: false)
                    .ConfigureAwait(false);
            }

            return outcome.Result!;
        }
        finally
        {
            if (!_options.PersistConnection)
            {
                Disconnect();
            }

            _gate.Release();
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        Disconnect();

        // The semaphore is deliberately not disposed: a call that was already in flight may
        // still release it, and SemaphoreSlim holds no unmanaged resource until its wait
        // handle is requested.
        return ValueTask.CompletedTask;
    }

    /// <summary>Connects when there is no live connection.</summary>
    /// <returns>Null on success, or the failure to return to the caller.</returns>
    private async ValueTask<IpcClientResult?> EnsureConnectedAsync(CancellationToken caller)
    {
        if (_pipe is not null)
        {
            return null;
        }

        var now = _time.GetUtcNow();
        if (now < _nextAttemptUtc)
        {
            _logger.Debug(
                "IPC reconnect is backing off for another "
                    + (long)(_nextAttemptUtc - now).TotalMilliseconds + " ms.",
                "ipc.client.backoff");
            return IpcClientResult.Failed(
                IpcClientFailureKind.Unavailable,
                "Reconnect is backing off after a failure.");
        }

        var pipe = new NamedPipeClientStream(
            ".",
            _options.PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(caller);
        timeout.CancelAfter(_options.ConnectTimeout);

        try
        {
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);

            if (_options.RequirePrivilegedServer)
            {
                var resolver = _options.ServerOwnerResolver ?? IpcClientNativeMethods.ReadPipeOwnerSid;
                var owner = resolver(pipe.SafePipeHandle);
                if (!IpcClientNativeMethods.IsPrivilegedServerSid(owner))
                {
                    pipe.Dispose();
                    var ownerText = owner?.Value ?? "unknown";
                    _logger.Warning(
                        "IPC pipe '" + _options.PipeName + "' is owned by untrusted SID " + ownerText + ".",
                        "ipc.client.untrusted_server");
                    return Unavailable("The IPC pipe owner is not a privileged system account.");
                }
            }

            _pipe = pipe;
            ResetBackoff();
            _logger.Info("IPC connected to " + PipePrefix + _options.PipeName + ".", "ipc.client.connected");
            return null;
        }
        catch (OperationCanceledException) when (caller.IsCancellationRequested)
        {
            pipe.Dispose();
            throw;
        }
        catch (OperationCanceledException)
        {
            pipe.Dispose();
            return Unavailable(
                "The service did not accept a connection within "
                    + _options.ConnectTimeout.TotalMilliseconds + " ms.");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or TimeoutException or ObjectDisposedException or Win32Exception)
        {
            pipe.Dispose();
            return Unavailable("The service is not reachable: " + exception.Message);
        }
    }

    private async ValueTask<TransactOutcome> TransactAsync(
        NamedPipeClientStream pipe,
        string operation,
        JsonElement? payload,
        TimeSpan requestTimeout,
        CancellationToken caller,
        bool allowStaleRetry)
    {
        var correlationId = Guid.NewGuid().ToString("D");
        var request = IpcMessages.Request(correlationId, operation, payload);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(caller);
        timeout.CancelAfter(requestTimeout);

        var writeCompleted = false;
        try
        {
            await IpcStreamFraming.WriteAsync(pipe, request, timeout.Token).ConfigureAwait(false);
            writeCompleted = true;

            var read = await IpcStreamFraming.ReadAsync(pipe, timeout.Token).ConfigureAwait(false);

            if (read.IsEndOfStream)
            {
                if (allowStaleRetry)
                {
                    return TransactOutcome.Stale;
                }

                return TransactOutcome.Done(
                    Lost(IpcClientFailureKind.Transport, "The service closed the connection."));
            }

            if (read.IsFatal)
            {
                return TransactOutcome.Done(
                    Lost(
                        IpcClientFailureKind.Protocol,
                        "The reply could not be read: " + read.Error!.Message));
            }

            var decoded = read.Decoded!;
            if (!decoded.IsSuccess)
            {
                return TransactOutcome.Done(
                    Lost(
                        IpcClientFailureKind.Protocol,
                        "The service sent a frame that breaks the contract: " + decoded.Error!.Message));
            }

            var response = decoded.Envelope!;
            if (response.CorrelationId != correlationId
                || (response.Operation is not null && response.Operation != operation))
            {
                return TransactOutcome.Done(
                    Lost(
                        IpcClientFailureKind.Protocol,
                        "The reply does not answer this request; the connection is out of step."));
            }

            // Any well-formed answer proves the link is healthy, including a typed refusal.
            ResetBackoff();
            return TransactOutcome.Done(IpcClientResult.Answered(response));
        }
        catch (OperationCanceledException) when (caller.IsCancellationRequested)
        {
            Disconnect();
            throw;
        }
        catch (OperationCanceledException)
        {
            return TransactOutcome.Done(
                Lost(
                    IpcClientFailureKind.Timeout,
                    "The service did not answer within " + requestTimeout.TotalMilliseconds + " ms."));
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            if (allowStaleRetry && !writeCompleted)
            {
                return TransactOutcome.Stale;
            }

            return TransactOutcome.Done(
                Lost(IpcClientFailureKind.Transport, "The IPC connection failed: " + exception.Message));
        }
    }

    private readonly record struct TransactOutcome(IpcClientResult? Result, bool IsStale)
    {
        public static TransactOutcome Stale => new(null, true);
        public static TransactOutcome Done(IpcClientResult result) => new(result, false);
    }

    private IpcClientResult Unavailable(string message)
    {
        Disconnect();
        var delay = ScheduleReconnect();
        _logger.Warning(
            message + " Next attempt in " + (long)delay.TotalMilliseconds + " ms.",
            "ipc.client.unavailable");
        return IpcClientResult.Failed(IpcClientFailureKind.Unavailable, message);
    }

    private IpcClientResult Lost(IpcClientFailureKind kind, string message)
    {
        Disconnect();
        var delay = ScheduleReconnect();
        _logger.Warning(
            message + " Next attempt in " + (long)delay.TotalMilliseconds + " ms.",
            "ipc.client.failed");
        return IpcClientResult.Failed(kind, message);
    }

    private TimeSpan ScheduleReconnect()
    {
        var next = _backoff == TimeSpan.Zero
            ? _options.InitialReconnectDelay
            : TimeSpan.FromTicks(
                (long)Math.Min(
                    _backoff.Ticks * _options.BackoffMultiplier,
                    _options.MaxReconnectDelay.Ticks));

        _backoff = next;
        _nextAttemptUtc = _time.GetUtcNow() + next;
        return next;
    }

    private void ResetBackoff()
    {
        _backoff = TimeSpan.Zero;
        _nextAttemptUtc = default;
    }

    private void Disconnect()
    {
        var pipe = Interlocked.Exchange(ref _pipe, null);
        pipe?.Dispose();
    }

    private static void Validate(IpcClientOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.PipeName))
        {
            throw new ArgumentException("PipeName must not be blank.", nameof(options));
        }

        if (options.ConnectTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "ConnectTimeout must be positive.");
        }

        if (options.RequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "RequestTimeout must be positive.");
        }

        if (options.RestoreRequestTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "RestoreRequestTimeout must be positive.");
        }

        if (options.InitialReconnectDelay <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "InitialReconnectDelay must be positive.");
        }

        if (options.MaxReconnectDelay < options.InitialReconnectDelay)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "MaxReconnectDelay must be at least InitialReconnectDelay.");
        }

        if (!double.IsFinite(options.BackoffMultiplier) || options.BackoffMultiplier < 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "BackoffMultiplier must be a finite number of at least 1.");
        }
    }
}
