using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Recovery;
using DeviceControl.Core.State;
using DeviceControl.Core.Tests.Actions;
using DeviceControl.Core.Tests.Logging;
using Xunit;

namespace DeviceControl.Core.Tests.Ipc;

public sealed class IpcStreamClientTests
{
    private static StructuredLogger CreateLogger(RecordingLogSink sink, TimeProvider? clock = null) =>
        new(sink, LogLevel.Debug, clock);

    [Fact]
    public async Task StatusAndAction_DispatchThroughIpcRequestRouterOverStreams()
    {
        var sink = new RecordingLogSink();
        var logger = CreateLogger(sink);
        var executor = new StubExecutor();
        var caller = new IpcCallerIdentity
        {
            ProcessId = 4242,
            Principal = "1000",
            PrincipalLabel = "uid",
            IsInteractive = true,
            SessionId = 3,
        };
        var startedAt = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
        var router = new IpcRequestRouter(
            logger,
            serviceProcessId: 1001,
            startedAtUtc: startedAt,
            recovery: static () => null,
            actions: () => executor);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task? serverLoop = null;
        var connector = new DelegateConnector((_, _) =>
        {
            var (clientStream, serverStream) = DuplexPipeStream.CreatePair();
            serverLoop = RunRouterLoopAsync(serverStream, router, caller, cts.Token);
            return ValueTask.FromResult(IpcStreamConnectResult.Connected(clientStream, "mem://router"));
        });

        await using var client = new IpcStreamClient(
            connector,
            new IpcStreamClientOptions
            {
                ConnectTimeout = TimeSpan.FromSeconds(2),
                RequestTimeout = TimeSpan.FromSeconds(2),
                PersistConnection = true,
            },
            logger);

        var status = await client.StatusAsync(cts.Token);
        Assert.True(status.IsSuccess);
        Assert.Equal(IpcProtocol.Version, status.Response!.ProtocolVersion);
        Assert.True(IpcPayload.TryRead(status.Response.Payload, out IpcStatusPayload? statusPayload, out _));
        Assert.Equal(1001, statusPayload!.ServiceProcessId);
        Assert.Equal(startedAt, statusPayload.StartedAtUtc);

        var actionPayload = JsonSerializer.SerializeToElement(
            new IpcActionPayload
            {
                ActionId = "camera.off",
                Trigger = "hotkey",
                PersistOnCleanExit = true,
            },
            IpcJson.Options);
        var actionResult = await client.RequestAsync(IpcOperations.Action, actionPayload, cts.Token);
        Assert.True(actionResult.IsSuccess);
        Assert.True(IpcPayload.TryRead(actionResult.Response!.Payload, out IpcActionResultPayload? outcome, out _));
        Assert.Equal(ActionStatus.Ok, outcome!.Status);
        Assert.Equal("off", outcome.VerifiedState);
        Assert.Equal("device-disable", outcome.Mechanism);

        var recorded = Assert.Single(executor.Calls);
        Assert.Equal("camera.off", recorded.ActionId);
        Assert.Contains("uid=1000", recorded.Caller);
        Assert.DoesNotContain("uid=uid=", recorded.Caller);
        Assert.True(recorded.PersistOnCleanExit);

        var unsupportedPayload = JsonSerializer.SerializeToElement(
            new IpcActionPayload
            {
                ActionId = "wifi.off",
                Trigger = "hotkey",
            },
            IpcJson.Options);
        var unsupported = await client.RequestAsync(IpcOperations.Action, unsupportedPayload, cts.Token);
        Assert.True(unsupported.IsAnswered);
        Assert.False(unsupported.IsSuccess);
        Assert.Equal(IpcErrorCode.Unavailable, unsupported.ServiceError!.Code);

        await cts.CancelAsync();
        if (serverLoop is not null)
        {
            await serverLoop;
        }
    }

    [Fact]
    public async Task BackoffAndBypassBackoff_RespectClockProgression()
    {
        var clock = new ManualTimeProvider();
        var sink = new RecordingLogSink();
        var logger = CreateLogger(sink, clock);
        var connectAttempts = 0;
        var shouldSucceed = false;

        var connector = new DelegateConnector((_, _) =>
        {
            connectAttempts++;
            if (!shouldSucceed)
            {
                return ValueTask.FromResult(IpcStreamConnectResult.Unavailable("daemon offline"));
            }

            var (clientStream, serverStream) = DuplexPipeStream.CreatePair();
            serverStream.Dispose();
            return ValueTask.FromResult(IpcStreamConnectResult.Connected(clientStream, "unix://fake"));
        });

        await using var client = new IpcStreamClient(
            connector,
            new IpcStreamClientOptions
            {
                InitialReconnectDelay = TimeSpan.FromMilliseconds(100),
                MaxReconnectDelay = TimeSpan.FromMilliseconds(250),
                BackoffMultiplier = 2.0,
                PersistConnection = false,
            },
            logger,
            clock);

        Assert.Equal(TimeSpan.Zero, client.ReconnectDelay);

        var first = await client.StatusAsync(CancellationToken.None);
        Assert.Equal(IpcClientFailureKind.Unavailable, first.Failure);
        Assert.Equal(1, connectAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(100), client.ReconnectDelay);
        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromMilliseconds(100), client.NextAttemptUtc);

        var gated = await client.StatusAsync(CancellationToken.None);
        Assert.Equal(IpcClientFailureKind.Unavailable, gated.Failure);
        Assert.Equal(1, connectAttempts);

        var bypassed = await client.RequestAsync(
            IpcOperations.Status,
            payload: null,
            CancellationToken.None,
            requestTimeout: null,
            bypassBackoff: true);
        Assert.Equal(IpcClientFailureKind.Unavailable, bypassed.Failure);
        Assert.Equal(2, connectAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(200), client.ReconnectDelay);

        clock.Advance(TimeSpan.FromMilliseconds(200));
        var third = await client.StatusAsync(CancellationToken.None);
        Assert.Equal(IpcClientFailureKind.Unavailable, third.Failure);
        Assert.Equal(3, connectAttempts);
        Assert.Equal(TimeSpan.FromMilliseconds(250), client.ReconnectDelay);
    }

    [Fact]
    public async Task ReusedIdleStreamClosedAtEof_ReconnectsOnceAndSucceeds()
    {
        var sink = new RecordingLogSink();
        var logger = CreateLogger(sink);
        var router = new IpcRequestRouter(
            logger,
            serviceProcessId: 2020,
            startedAtUtc: new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero));
        var caller = new IpcCallerIdentity
        {
            ProcessId = 55,
            Principal = "uid=1000",
            PrincipalLabel = "uid",
            IsInteractive = true,
            SessionId = 1,
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var connectionNumber = 0;
        Task? firstLoop = null;
        Task? secondLoop = null;

        var connector = new DelegateConnector((_, _) =>
        {
            connectionNumber++;
            var (clientStream, serverStream) = DuplexPipeStream.CreatePair();
            if (connectionNumber == 1)
            {
                firstLoop = HandleRequestsAsync(serverStream, router, caller, maxRequests: 1, cts.Token);
            }
            else
            {
                secondLoop = RunRouterLoopAsync(serverStream, router, caller, cts.Token);
            }

            return ValueTask.FromResult(IpcStreamConnectResult.Connected(clientStream, "mem://pair-" + connectionNumber));
        });

        await using var client = new IpcStreamClient(
            connector,
            new IpcStreamClientOptions { PersistConnection = true },
            logger);

        var first = await client.StatusAsync(cts.Token);
        Assert.True(first.IsSuccess);
        await firstLoop!;

        var second = await client.StatusAsync(cts.Token);
        Assert.True(second.IsSuccess);
        Assert.Equal(2, connectionNumber);

        await cts.CancelAsync();
        if (secondLoop is not null)
        {
            await secondLoop;
        }
    }

    [Fact]
    public async Task NonPersistentClient_ReconnectsPerRequest()
    {
        var sink = new RecordingLogSink();
        var logger = CreateLogger(sink);
        var router = new IpcRequestRouter(
            logger,
            serviceProcessId: 3030,
            startedAtUtc: DateTimeOffset.UtcNow);
        var caller = new IpcCallerIdentity
        {
            ProcessId = 77,
            Principal = "uid=1000",
            PrincipalLabel = "uid",
            IsInteractive = true,
            SessionId = 1,
        };

        var connections = 0;
        var serverTasks = new List<Task>();

        var connector = new DelegateConnector((_, _) =>
        {
            connections++;
            var (clientStream, serverStream) = DuplexPipeStream.CreatePair();
            serverTasks.Add(HandleRequestsAsync(serverStream, router, caller, maxRequests: 1, CancellationToken.None));
            return ValueTask.FromResult(IpcStreamConnectResult.Connected(clientStream, "mem://ephemeral"));
        });

        await using var client = new IpcStreamClient(
            connector,
            new IpcStreamClientOptions { PersistConnection = false },
            logger);

        Assert.True((await client.StatusAsync(CancellationToken.None)).IsSuccess);
        Assert.True((await client.StatusAsync(CancellationToken.None)).IsSuccess);
        Assert.Equal(2, connections);

        await Task.WhenAll(serverTasks);
    }

    [Fact]
    public async Task ProtocolMismatch_UsesGenericDefaultOrCustomFormatter()
    {
        var sink = new RecordingLogSink();
        var logger = CreateLogger(sink);

        await using (var defaultClient = new IpcStreamClient(
            MismatchConnector(),
            new IpcStreamClientOptions { PersistConnection = false },
            logger))
        {
            var result = await defaultClient.StatusAsync(CancellationToken.None);
            Assert.Equal(IpcClientFailureKind.Protocol, result.Failure);
            Assert.Contains("incompatible IPC protocol version", result.FailureMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(".ps1", result.FailureMessage, StringComparison.OrdinalIgnoreCase);
        }

        await using (var customClient = new IpcStreamClient(
            MismatchConnector(),
            new IpcStreamClientOptions
            {
                PersistConnection = false,
                FormatProtocolMismatchMessage = detail => "CUSTOM:" + detail,
            },
            logger))
        {
            var result = await customClient.StatusAsync(CancellationToken.None);
            Assert.Equal(IpcClientFailureKind.Protocol, result.Failure);
            Assert.StartsWith("CUSTOM:", result.FailureMessage, StringComparison.Ordinal);
        }
    }

    private static DelegateConnector MismatchConnector() => new((_, _) =>
    {
        var (clientStream, serverStream) = DuplexPipeStream.CreatePair();
        _ = Task.Run(async () =>
        {
            using (serverStream)
            {
                _ = await IpcStreamFraming.ReadAsync(serverStream, CancellationToken.None);
                var badJson = Encoding.UTF8.GetBytes("{\"protocolVersion\":999,\"correlationId\":\"x\",\"messageType\":\"response\"}");
                var header = BitConverter.GetBytes(badJson.Length);
                await serverStream.WriteAsync(header);
                await serverStream.WriteAsync(badJson);
                await serverStream.FlushAsync();
            }
        });
        return ValueTask.FromResult(IpcStreamConnectResult.Connected(clientStream, "mem://mismatch"));
    });

    private static Task RunRouterLoopAsync(
        Stream serverStream,
        IpcRequestRouter router,
        IpcCallerIdentity caller,
        CancellationToken cancellationToken) =>
        HandleRequestsAsync(serverStream, router, caller, maxRequests: int.MaxValue, cancellationToken);

    private static async Task HandleRequestsAsync(
        Stream serverStream,
        IpcRequestRouter router,
        IpcCallerIdentity caller,
        int maxRequests,
        CancellationToken cancellationToken)
    {
        using (serverStream)
        {
            for (var handled = 0; handled < maxRequests; handled++)
            {
                IpcFrameReadResult read;
                try
                {
                    read = await IpcStreamFraming.ReadAsync(serverStream, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (read.IsEndOfStream || read.IsFatal || !read.Decoded!.IsSuccess)
                {
                    return;
                }

                var response = await router.RouteAsync(read.Decoded.Envelope!, caller, cancellationToken);
                await IpcStreamFraming.WriteAsync(serverStream, response, cancellationToken);
            }
        }
    }

    private sealed class StubExecutor : IActionCommandExecutor
    {
        public List<ActionCommand> Calls { get; } = [];

        public bool CanExecute(string actionId) => actionId == "camera.off";

        public ValueTask<ActionCommandOutcome> ExecuteAsync(
            ActionCommand command,
            CancellationToken cancellationToken)
        {
            Calls.Add(command);
            return ValueTask.FromResult(
                new ActionCommandOutcome
                {
                    Mechanism = "device-disable",
                    Result = ActionHandlerResult.Ok("off"),
                });
        }
    }

    private sealed class DelegateConnector(
        Func<TimeSpan, CancellationToken, ValueTask<IpcStreamConnectResult>> connect)
        : IIpcStreamConnector
    {
        public ValueTask<IpcStreamConnectResult> ConnectAsync(
            TimeSpan connectTimeout,
            CancellationToken cancellationToken) =>
            connect(connectTimeout, cancellationToken);
    }

    private sealed class DuplexPipeStream : Stream
    {
        private readonly Stream _read;
        private readonly Stream _write;
        private int _disposed;

        private DuplexPipeStream(PipeReader inbound, PipeWriter outbound)
        {
            _read = inbound.AsStream();
            _write = outbound.AsStream();
        }

        public static (Stream First, Stream Second) CreatePair()
        {
            var aToB = new Pipe();
            var bToA = new Pipe();
            return (
                new DuplexPipeStream(bToA.Reader, aToB.Writer),
                new DuplexPipeStream(aToB.Reader, bToA.Writer));
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => _write.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) =>
            _write.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) =>
            _read.Read(buffer, offset, count);

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _read.ReadAsync(buffer, cancellationToken);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            _write.Write(buffer, offset, count);

        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            await _write.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            await _write.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _write.Dispose();
                _read.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
