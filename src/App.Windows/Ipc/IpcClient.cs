using System.ComponentModel;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;

namespace DeviceControl.App.Windows.Ipc;

public sealed class IpcClient : IAsyncDisposable
{
    private const string PipePrefix = @"\\.\pipe\";

    private readonly IpcClientOptions _options;
    private readonly IpcStreamClient _inner;

    public IpcClient(IpcClientOptions options, ILogger logger, TimeProvider? timeProvider = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentNullException.ThrowIfNull(logger);

        if (string.IsNullOrWhiteSpace(_options.PipeName))
        {
            throw new ArgumentException("PipeName must not be blank.", nameof(options));
        }

        _inner = new IpcStreamClient(
            new NamedPipeIpcStreamConnector(_options, logger),
            _options.ToStreamClientOptions(),
            logger,
            timeProvider);
    }

    public IpcClientOptions Options => _options;

    internal TimeSpan ReconnectDelay => _inner.ReconnectDelay;

    internal DateTimeOffset NextAttemptUtc => _inner.NextAttemptUtc;

    public ValueTask<IpcClientResult> StatusAsync(CancellationToken cancellationToken) =>
        _inner.StatusAsync(cancellationToken);

    public ValueTask<IpcClientResult> RequestAsync(
        string operation,
        JsonElement? payload,
        CancellationToken cancellationToken,
        TimeSpan? requestTimeout = null) =>
        _inner.RequestAsync(operation, payload, cancellationToken, requestTimeout);

    internal ValueTask<IpcClientResult> RequestAsync(
        string operation,
        JsonElement? payload,
        CancellationToken cancellationToken,
        TimeSpan? requestTimeout,
        bool bypassBackoff) =>
        _inner.RequestAsync(operation, payload, cancellationToken, requestTimeout, bypassBackoff);

    public ValueTask DisposeAsync() => _inner.DisposeAsync();

    private sealed class NamedPipeIpcStreamConnector(IpcClientOptions options, ILogger logger)
        : IIpcStreamConnector
    {
        public async ValueTask<IpcStreamConnectResult> ConnectAsync(
            TimeSpan connectTimeout,
            CancellationToken cancellationToken)
        {
            var pipe = new NamedPipeClientStream(
                ".",
                options.PipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(connectTimeout);

            try
            {
                await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);

                if (options.RequirePrivilegedServer)
                {
                    var resolver = options.ServerOwnerResolver ?? IpcClientNativeMethods.ReadPipeOwnerSid;
                    var owner = resolver(pipe.SafePipeHandle);
                    if (!IpcClientNativeMethods.IsPrivilegedServerSid(owner))
                    {
                        pipe.Dispose();
                        var ownerText = owner?.Value ?? "unknown";
                        logger.Warning(
                            "IPC pipe '" + options.PipeName + "' is owned by untrusted SID " + ownerText + ".",
                            "ipc.client.untrusted_server");
                        return IpcStreamConnectResult.Unavailable(
                            "The IPC pipe owner is not a privileged system account.");
                    }
                }

                return IpcStreamConnectResult.Connected(
                    pipe,
                    PipePrefix + options.PipeName,
                    () => pipe.IsConnected);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                pipe.Dispose();
                throw;
            }
            catch (OperationCanceledException)
            {
                pipe.Dispose();
                return IpcStreamConnectResult.Unavailable(
                    "The service did not accept a connection within "
                        + options.ConnectTimeout.TotalMilliseconds + " ms.");
            }
            catch (Exception exception) when (
                exception is IOException
                    or UnauthorizedAccessException
                    or TimeoutException
                    or ObjectDisposedException
                    or Win32Exception)
            {
                pipe.Dispose();
                return IpcStreamConnectResult.Unavailable(
                    "The service is not reachable: " + exception.Message);
            }
        }
    }
}
