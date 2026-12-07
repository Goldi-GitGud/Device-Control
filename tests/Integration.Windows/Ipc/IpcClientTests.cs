using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Ipc;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace DeviceControl.Integration.Windows.Ipc;

public sealed class IpcClientTests
{
    private static string UniquePipeName() => "DeviceControl.test." + Guid.NewGuid().ToString("N");

    private static IpcClientOptions OptionsFor(
        string pipeName,
        TimeSpan? connectTimeout = null,
        TimeSpan? requestTimeout = null,
        TimeSpan? initialDelay = null,
        TimeSpan? maxDelay = null,
        double? multiplier = null,
        bool persistConnection = true,
        bool requirePrivilegedServer = false,
        Func<SafePipeHandle, SecurityIdentifier?>? serverOwnerResolver = null) => new()
        {
            PipeName = pipeName,
            ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(2),
            RequestTimeout = requestTimeout ?? TimeSpan.FromSeconds(5),
            InitialReconnectDelay = initialDelay ?? TimeSpan.FromMilliseconds(250),
            MaxReconnectDelay = maxDelay ?? TimeSpan.FromSeconds(30),
            BackoffMultiplier = multiplier ?? 2.0,
            PersistConnection = persistConnection,
            RequirePrivilegedServer = requirePrivilegedServer,
            ServerOwnerResolver = serverOwnerResolver,
        };

    [Fact]
    public async Task StatusAsync_ReturnsTheServicePayload()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = new IpcClient(OptionsFor(server.PipeName), new RecordingLogger());

        var result = await client.StatusAsync(CancellationToken.None);

        Assert.True(result.IsSuccess, result.FailureMessage);
        Assert.True(result.IsAnswered);
        Assert.Null(result.Failure);
        var payload = JsonSerializer.Deserialize<IpcStatusPayload>(
            result.Response!.Payload!.Value,
            IpcJson.Options);
        Assert.NotNull(payload);
        Assert.Equal(Environment.ProcessId, payload.ServiceProcessId);
        Assert.Equal(TimeSpan.Zero, payload.StartedAtUtc.Offset);

        // A healthy answer clears the backoff entirely.
        Assert.Equal(TimeSpan.Zero, client.ReconnectDelay);
        Assert.Equal(default(DateTimeOffset), client.NextAttemptUtc);
    }

    [Fact]
    public async Task RequestsReuseOneConnection()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = new IpcClient(OptionsFor(server.PipeName), new RecordingLogger());

        Assert.True((await client.StatusAsync(CancellationToken.None)).IsSuccess);
        Assert.True((await client.StatusAsync(CancellationToken.None)).IsSuccess);

        Assert.Single(server.Logger.Entries, entry => entry.Event == "ipc.client.connected");
    }

    [Fact]
    public async Task ServiceRefusal_IsAnAnswerAndKeepsTheConnection()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = new IpcClient(OptionsFor(server.PipeName), new RecordingLogger());

        var refusal = await client.RequestAsync(
            IpcOperations.Reset,
            payload: null,
            CancellationToken.None);

        Assert.True(refusal.IsAnswered);
        Assert.False(refusal.IsSuccess);
        Assert.Null(refusal.Failure);
        Assert.Equal(IpcErrorCode.Unavailable, refusal.ServiceError!.Code);

        // A refusal is not a broken link: the next call must not reconnect.
        Assert.True((await client.StatusAsync(CancellationToken.None)).IsSuccess);
        Assert.Single(server.Logger.Entries, entry => entry.Event == "ipc.client.connected");
    }

    [Fact]
    public async Task ReconnectsAfterTheServiceRestarts()
    {
        var clock = new TestClock();
        var pipeName = UniquePipeName();
        var options = OptionsFor(
            pipeName,
            connectTimeout: TimeSpan.FromSeconds(1),
            requestTimeout: TimeSpan.FromSeconds(1),
            initialDelay: TimeSpan.FromMilliseconds(50),
            maxDelay: TimeSpan.FromMilliseconds(50));
        await using var client = new IpcClient(options, new RecordingLogger(), clock);

        await using (var first = await RunningIpcServer.StartAsync(pipeName: pipeName))
        {
            Assert.True((await client.StatusAsync(CancellationToken.None)).IsSuccess);
        }

        var lost = await client.StatusAsync(CancellationToken.None);
        Assert.False(lost.IsAnswered);
        Assert.NotNull(lost.Failure);
        Assert.True(client.ReconnectDelay > TimeSpan.Zero);

        // A call inside the backoff window does not touch the pipe.
        var gated = await client.StatusAsync(CancellationToken.None);
        Assert.Equal(IpcClientFailureKind.Unavailable, gated.Failure);

        clock.Advance(options.InitialReconnectDelay);

        await using (var second = await RunningIpcServer.StartAsync(pipeName: pipeName))
        {
            var recovered = await client.StatusAsync(CancellationToken.None);
            Assert.True(recovered.IsSuccess, recovered.FailureMessage);
            Assert.Equal(TimeSpan.Zero, client.ReconnectDelay);
        }
    }

    [Fact]
    public async Task ReturnsUnavailableWhenNoServiceIsListening()
    {
        var clock = new TestClock();
        var options = OptionsFor(
            UniquePipeName(),
            connectTimeout: TimeSpan.FromMilliseconds(100),
            requestTimeout: TimeSpan.FromMilliseconds(100),
            initialDelay: TimeSpan.FromSeconds(1),
            maxDelay: TimeSpan.FromSeconds(1));
        await using var client = new IpcClient(options, new RecordingLogger(), clock);

        var result = await client.StatusAsync(CancellationToken.None);

        Assert.False(result.IsAnswered);
        Assert.Equal(IpcClientFailureKind.Unavailable, result.Failure);
        Assert.False(string.IsNullOrWhiteSpace(result.FailureMessage));
        Assert.Equal(TimeSpan.FromSeconds(1), client.ReconnectDelay);
        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromSeconds(1), client.NextAttemptUtc);

        var gated = await client.StatusAsync(CancellationToken.None);
        Assert.Equal(IpcClientFailureKind.Unavailable, gated.Failure);
        Assert.Contains("backing off", gated.FailureMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Timeout_IsReportedAndTheConnectionIsClosed()
    {
        var pipeName = UniquePipeName();
        await using var stall = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);

        var accepted = stall.WaitForConnectionAsync();
        await using var client = new IpcClient(
            OptionsFor(pipeName, connectTimeout: TimeSpan.FromSeconds(1), requestTimeout: TimeSpan.FromMilliseconds(150)),
            new RecordingLogger());

        var call = client.StatusAsync(CancellationToken.None).AsTask();
        await accepted.WaitAsync(TimeSpan.FromSeconds(10));
        var result = await call;

        Assert.False(result.IsAnswered);
        Assert.Equal(IpcClientFailureKind.Timeout, result.Failure);

        // The timed-out connection must not be reused: a late reply would be misread.
        Assert.True(client.ReconnectDelay > TimeSpan.Zero);
    }

    [Fact]
    public async Task CallerCancellation_IsPropagated()
    {
        var pipeName = UniquePipeName();
        await using var stall = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);

        var accepted = stall.WaitForConnectionAsync();
        await using var client = new IpcClient(
            OptionsFor(pipeName, connectTimeout: TimeSpan.FromSeconds(1), requestTimeout: TimeSpan.FromSeconds(30)),
            new RecordingLogger());

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var call = client.StatusAsync(cancellation.Token).AsTask();
        await accepted.WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await call);
    }

    [Fact]
    public async Task BackoffGrowsAndIsCapped()
    {
        var clock = new TestClock();
        var options = OptionsFor(
            UniquePipeName(),
            connectTimeout: TimeSpan.FromMilliseconds(30),
            requestTimeout: TimeSpan.FromMilliseconds(30),
            initialDelay: TimeSpan.FromMilliseconds(100),
            maxDelay: TimeSpan.FromMilliseconds(350));
        await using var client = new IpcClient(options, new RecordingLogger(), clock);

        Assert.Equal(TimeSpan.Zero, client.ReconnectDelay);

        await client.StatusAsync(CancellationToken.None);
        Assert.Equal(TimeSpan.FromMilliseconds(100), client.ReconnectDelay);
        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromMilliseconds(100), client.NextAttemptUtc);

        clock.Advance(TimeSpan.FromMilliseconds(100));
        await client.StatusAsync(CancellationToken.None);
        Assert.Equal(TimeSpan.FromMilliseconds(200), client.ReconnectDelay);

        clock.Advance(TimeSpan.FromMilliseconds(200));
        await client.StatusAsync(CancellationToken.None);
        Assert.Equal(TimeSpan.FromMilliseconds(350), client.ReconnectDelay);

        clock.Advance(TimeSpan.FromMilliseconds(350));
        await client.StatusAsync(CancellationToken.None);
        Assert.Equal(TimeSpan.FromMilliseconds(350), client.ReconnectDelay);
    }

    [Fact]
    public async Task OperationOutsideTheAllowlist_Throws()
    {
        await using var client = new IpcClient(
            OptionsFor(UniquePipeName()),
            new RecordingLogger());

        await Assert.ThrowsAsync<ArgumentException>(
            async () => await client.RequestAsync("delete-everything", null, CancellationToken.None));
    }

    [Fact]
    public async Task CallAfterDispose_Throws()
    {
        var client = new IpcClient(OptionsFor(UniquePipeName()), new RecordingLogger());
        await client.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            async () => await client.StatusAsync(CancellationToken.None));
    }

    [Fact]
    public void InvalidOptions_AreRejected()
    {
        var logger = new RecordingLogger();

        Assert.Throws<ArgumentException>(
            () => new IpcClient(OptionsFor(" "), logger));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new IpcClient(OptionsFor("p", connectTimeout: TimeSpan.Zero), logger));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new IpcClient(OptionsFor("p", requestTimeout: TimeSpan.Zero), logger));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new IpcClient(OptionsFor("p", initialDelay: TimeSpan.Zero), logger));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new IpcClient(
                OptionsFor("p", initialDelay: TimeSpan.FromSeconds(2), maxDelay: TimeSpan.FromSeconds(1)),
                logger));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new IpcClient(OptionsFor("p", multiplier: 0.5), logger));
    }

    [Fact]
    public void DefaultOptions_RequirePrivilegedServer()
    {
        Assert.True(IpcClientOptions.Default.RequirePrivilegedServer);
    }

    [Fact]
    public void IsPrivilegedServerSid_AcceptsSystemAndAdministratorsAndRejectsUsers()
    {
        Assert.True(IpcClientNativeMethods.IsPrivilegedServerSid(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)));
        Assert.True(IpcClientNativeMethods.IsPrivilegedServerSid(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)));

        Assert.False(IpcClientNativeMethods.IsPrivilegedServerSid(null));
        Assert.False(IpcClientNativeMethods.IsPrivilegedServerSid(
            new SecurityIdentifier(WellKnownSidType.WorldSid, null)));
        Assert.False(IpcClientNativeMethods.IsPrivilegedServerSid(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null)));
        Assert.False(IpcClientNativeMethods.IsPrivilegedServerSid(
            new SecurityIdentifier("S-1-5-21-100-200-300-1001")));
    }

    [Fact]
    public async Task UntrustedPipeOwner_IsRefusedWithoutSendingRequest()
    {
        await using var server = await RunningIpcServer.StartAsync();
        var logger = new RecordingLogger();
        var options = OptionsFor(
            server.PipeName,
            requirePrivilegedServer: true,
            serverOwnerResolver: _ => new SecurityIdentifier("S-1-5-21-100-200-300-1001"));
        await using var client = new IpcClient(options, logger);

        var result = await client.StatusAsync(CancellationToken.None);

        Assert.False(result.IsAnswered);
        Assert.Equal(IpcClientFailureKind.Unavailable, result.Failure);
        Assert.Contains(logger.Entries, entry => entry.Event == "ipc.client.untrusted_server");
        Assert.DoesNotContain(server.Logger.Entries, entry => entry.Event == "ipc.request.status");
    }

    [Theory]
    [InlineData(WellKnownSidType.LocalSystemSid)]
    [InlineData(WellKnownSidType.BuiltinAdministratorsSid)]
    public async Task TrustedPipeOwner_IsAccepted(WellKnownSidType sidType)
    {
        await using var server = await RunningIpcServer.StartAsync();
        var options = OptionsFor(
            server.PipeName,
            requirePrivilegedServer: true,
            serverOwnerResolver: _ => new SecurityIdentifier(sidType, null));
        await using var client = new IpcClient(options, new RecordingLogger());

        var result = await client.StatusAsync(CancellationToken.None);

        Assert.True(result.IsSuccess, result.FailureMessage);
        Assert.True(result.IsAnswered);
    }

    [Fact]
    public async Task ReadPipeOwnerSid_ResolvesNativeExportsAndReadsRealPipeOwner()
    {
        Assert.True(NativeLibrary.TryLoad("advapi32.dll", out var advapi));
        try
        {
            Assert.True(NativeLibrary.TryGetExport(advapi, "GetSecurityInfo", out _));
        }
        finally
        {
            NativeLibrary.Free(advapi);
        }

        Assert.True(NativeLibrary.TryLoad("kernel32.dll", out var kernel));
        try
        {
            Assert.True(NativeLibrary.TryGetExport(kernel, "LocalFree", out _));
        }
        finally
        {
            NativeLibrary.Free(kernel);
        }

        await using var server = await RunningIpcServer.StartAsync();
        await using var pipe = await server.ConnectAsync();
        var owner = IpcClientNativeMethods.ReadPipeOwnerSid(pipe.SafePipeHandle);

        Assert.NotNull(owner);
        Assert.StartsWith("S-1-5-", owner.Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IdleDisconnectedClient_TransparentlyReconnectsWithoutBackoff()
    {
        await using var server = await RunningIpcServer.StartAsync(idleTimeout: TimeSpan.FromMilliseconds(100));
        await using var client = new IpcClient(
            OptionsFor(server.PipeName, persistConnection: true),
            new RecordingLogger());

        var first = await client.StatusAsync(CancellationToken.None);
        Assert.True(first.IsSuccess, first.FailureMessage);

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (DateTime.UtcNow < deadline
               && !server.Logger.Entries.Any(entry => entry.Event == "ipc.client.idle"))
        {
            await Task.Delay(20);
        }

        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.client.idle");

        var second = await client.StatusAsync(CancellationToken.None);
        Assert.True(second.IsSuccess, second.FailureMessage);
        Assert.Equal(TimeSpan.Zero, client.ReconnectDelay);
        Assert.Equal(2, server.Logger.Entries.Count(entry => entry.Event == "ipc.client.connected"));
    }

    [Fact]
    public async Task NonPersistentClient_ClosesConnectionAfterEachRequest()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = new IpcClient(
            OptionsFor(server.PipeName, persistConnection: false),
            new RecordingLogger());

        var first = await client.StatusAsync(CancellationToken.None);
        Assert.True(first.IsSuccess, first.FailureMessage);

        var second = await client.StatusAsync(CancellationToken.None);
        Assert.True(second.IsSuccess, second.FailureMessage);

        Assert.Equal(2, server.Logger.Entries.Count(entry => entry.Event == "ipc.client.connected"));
    }

    [Fact]
    public async Task ProtocolVersionMismatchReply_ReturnsActionableUpgradeMessage()
    {
        var pipeName = UniquePipeName();
        using var serverPipe = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous);

        var serverTask = Task.Run(async () =>
        {
            await serverPipe.WaitForConnectionAsync().ConfigureAwait(false);
            var read = await IpcStreamFraming.ReadAsync(serverPipe, CancellationToken.None).ConfigureAwait(false);
            Assert.NotNull(read.Decoded?.Envelope);
            var refusalJson = JsonSerializer.Serialize(
                new IpcEnvelope
                {
                    ProtocolVersion = 3,
                    CorrelationId = read.Decoded!.Envelope!.CorrelationId,
                    MessageType = IpcMessageType.Response,
                    Error = new IpcError
                    {
                        Code = IpcErrorCode.ProtocolMismatch,
                        Message = "Protocol version 4 is not supported; this build speaks version 3.",
                    },
                },
                IpcJson.Options);
            await serverPipe.WriteAsync(RawFrames.Frame(refusalJson)).ConfigureAwait(false);
            await serverPipe.FlushAsync().ConfigureAwait(false);
        });

        await using var client = new IpcClient(OptionsFor(pipeName), new RecordingLogger());
        var result = await client.StatusAsync(CancellationToken.None);
        await serverTask;

        Assert.False(result.IsAnswered);
        Assert.Equal(IpcClientFailureKind.Protocol, result.Failure);
        Assert.Contains("incompatible IPC protocol version", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains(@"tools\install\install-service.ps1", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains("without -RepairInstalled", result.FailureMessage, StringComparison.Ordinal);
    }
}
