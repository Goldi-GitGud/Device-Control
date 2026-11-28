using System.IO.Pipes;
using System.Text.Json;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using Xunit;

namespace DeviceControl.Integration.Windows.Ipc;

/// <summary>
/// Drives the real pipe server over a real named pipe: no in-process transport double, so
/// the DACL, the accept loop, the identity check and the framing are all exercised.
/// </summary>
public sealed class IpcServerWorkerTests
{
    private static string NewCorrelationId() => Guid.NewGuid().ToString("D");

    private static Task SendAsync(Stream stream, IpcEnvelope envelope) =>
        IpcStreamFraming.WriteAsync(stream, envelope, CancellationToken.None).AsTask();

    private static async Task<IpcEnvelope> ReadEnvelopeAsync(Stream stream)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await IpcStreamFraming.ReadAsync(stream, timeout.Token);

        Assert.True(result.IsFrame, "Expected a frame, but the read ended with " + result.Status + ".");
        Assert.True(
            result.Decoded!.IsSuccess,
            "Expected a decodable response: " + result.Decoded.Error?.Message);
        return result.Decoded.Envelope!;
    }

    private static async Task<IpcEnvelope> ReadFailureAsync(Stream stream)
    {
        var response = await ReadEnvelopeAsync(stream);

        Assert.Equal(IpcMessageType.Response, response.MessageType);
        Assert.NotNull(response.Error);
        return response;
    }

    private static async Task AssertClosedAsync(Stream stream)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var result = await IpcStreamFraming.ReadAsync(stream, timeout.Token);
            Assert.True(
                result.IsEndOfStream,
                "Expected the server to close the connection, but the read ended with " + result.Status + ".");
        }
        catch (IOException)
        {
            // A reset rather than a clean close; both mean the server hung up.
        }
    }

    [Fact]
    public async Task Status_ReturnsTheFrozenPayloadAndItsOwnProcessId()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = await server.ConnectAsync();

        var correlationId = NewCorrelationId();
        await SendAsync(client, IpcMessages.Request(correlationId, IpcOperations.Status));

        var response = await ReadEnvelopeAsync(client);
        Assert.Equal(IpcMessageType.Response, response.MessageType);
        Assert.Equal(correlationId, response.CorrelationId);
        Assert.Equal(IpcOperations.Status, response.Operation);
        Assert.Null(response.Error);
        Assert.NotNull(response.Payload);

        // The payload must be readable with exactly the frozen options, not merely present.
        var payload = JsonSerializer.Deserialize<IpcStatusPayload>(response.Payload!.Value, IpcJson.Options);
        Assert.NotNull(payload);
        Assert.Equal(Environment.ProcessId, payload.ServiceProcessId);
        Assert.Equal(TimeSpan.Zero, payload.StartedAtUtc.Offset);
        Assert.InRange(
            payload.StartedAtUtc,
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task ServesSeveralRequestsOnOneConnection()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = await server.ConnectAsync();

        var ids = Enumerable.Range(0, 3).Select(_ => NewCorrelationId()).ToArray();
        foreach (var id in ids)
        {
            await SendAsync(client, IpcMessages.Request(id, IpcOperations.Status));
        }

        foreach (var id in ids)
        {
            var response = await ReadEnvelopeAsync(client);
            Assert.Equal(id, response.CorrelationId);
            Assert.Equal(IpcOperations.Status, response.Operation);
            Assert.Null(response.Error);
        }
    }

    [Fact]
    public async Task MalformedFrame_GetsATypedErrorAndTheConnectionSurvives()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = await server.ConnectAsync();

        var correlationId = NewCorrelationId();
        var hostile = RawFrames.Frame(
            "{\"protocolVersion\":" + IpcProtocol.Version + ",\"correlationId\":\"" + correlationId
            + "\",\"messageType\":\"request\",\"operation\":\"status\",\"unexpected\":1}");
        await client.WriteAsync(hostile);

        var refusal = await ReadFailureAsync(client);
        Assert.Equal(IpcErrorCode.Malformed, refusal.Error!.Code);
        Assert.Equal(correlationId, refusal.CorrelationId);

        // The stream stayed in sync: a normal request still works on the same connection.
        await SendAsync(client, IpcMessages.Request(NewCorrelationId(), IpcOperations.Status));
        var response = await ReadEnvelopeAsync(client);
        Assert.Null(response.Error);
        Assert.NotNull(response.Payload);

        Assert.Contains(
            server.Logger.Entries,
            entry => entry.Event == "ipc.request.refused" && entry.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task UnknownOperation_IsRefusedWithUnknownOperation()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = await server.ConnectAsync();

        var correlationId = NewCorrelationId();
        await client.WriteAsync(RawFrames.Frame(
            "{\"protocolVersion\":" + IpcProtocol.Version + ",\"correlationId\":\"" + correlationId
            + "\",\"messageType\":\"request\",\"operation\":\"delete-everything\"}"));

        var refusal = await ReadFailureAsync(client);
        Assert.Equal(IpcErrorCode.UnknownOperation, refusal.Error!.Code);
        Assert.Equal(correlationId, refusal.CorrelationId);
    }

    [Theory]
    [InlineData(IpcOperations.Reset)]
    public async Task ReservedOperation_AnswersUnavailable(string operation)
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = await server.ConnectAsync();

        var correlationId = NewCorrelationId();
        await SendAsync(client, IpcMessages.Request(correlationId, operation));

        var refusal = await ReadFailureAsync(client);
        Assert.Equal(IpcErrorCode.Unavailable, refusal.Error!.Code);
        Assert.Equal(correlationId, refusal.CorrelationId);
        Assert.Equal(operation, refusal.Operation);
        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.request.unavailable");
    }

    [Fact]
    public async Task AClientMayNotSendAResponse()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = await server.ConnectAsync();

        var correlationId = NewCorrelationId();
        await client.WriteAsync(RawFrames.Frame(
            "{\"protocolVersion\":" + IpcProtocol.Version + ",\"correlationId\":\"" + correlationId
            + "\",\"messageType\":\"response\"}"));

        var refusal = await ReadFailureAsync(client);
        Assert.Equal(IpcErrorCode.Malformed, refusal.Error!.Code);
        Assert.Equal(correlationId, refusal.CorrelationId);
    }

    [Fact]
    public async Task ProtocolMismatch_IsRefusedThenTheConnectionCloses()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = await server.ConnectAsync();

        var correlationId = NewCorrelationId();
        await client.WriteAsync(RawFrames.Frame(
            "{\"protocolVersion\":" + (IpcProtocol.Version + 1)
            + ",\"correlationId\":\"" + correlationId
            + "\",\"messageType\":\"request\",\"operation\":\"status\"}"));

        var refusal = await ReadFailureAsync(client);
        Assert.Equal(IpcErrorCode.ProtocolMismatch, refusal.Error!.Code);
        Assert.Equal(correlationId, refusal.CorrelationId);

        // A different version has different framing rules as far as this build knows, so
        // there is nothing safe to read next.
        await AssertClosedAsync(client);
    }

    [Fact]
    public async Task OversizedPrefix_IsRefusedWithoutAFrameAndTheConnectionCloses()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.WriteAsync(RawFrames.PrefixOnly(IpcProtocol.MaxFrameBytes + 4096));

        // No correlation id can be recovered from a prefix, so the server has nothing to
        // match a reply to and closes instead of inventing one.
        await AssertClosedAsync(client);
        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.frame.fatal");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task NonPositiveDeclaredLength_ClosesTheConnection(int declared)
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await client.WriteAsync(RawFrames.PrefixOnly(declared));

        await AssertClosedAsync(client);
    }

    [Fact]
    public async Task ListenerSurvivesAnImmediateDisconnect()
    {
        await using var server = await RunningIpcServer.StartAsync();

        await using (var abandoned = await server.ConnectAsync())
        {
            // Connect and vanish without sending a byte.
        }

        await using var client = await server.ConnectAsync();
        var correlationId = NewCorrelationId();
        await SendAsync(client, IpcMessages.Request(correlationId, IpcOperations.Status));

        var response = await ReadEnvelopeAsync(client);
        Assert.Equal(correlationId, response.CorrelationId);
        Assert.Null(response.Error);
    }

    [Fact]
    public async Task IdleClient_IsDisconnectedAfterTheIdleTimeout()
    {
        await using var server = await RunningIpcServer.StartAsync(
            idleTimeout: TimeSpan.FromMilliseconds(250));
        await using var client = await server.ConnectAsync();

        await AssertClosedAsync(client);
        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.client.idle");
    }

    [Fact]
    public async Task ClientIdentity_IsResolvedAndLoggedWithTheSession()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var client = await server.ConnectAsync();

        await SendAsync(client, IpcMessages.Request(NewCorrelationId(), IpcOperations.Status));
        var response = await ReadEnvelopeAsync(client);

        // The DNS-free positive path: the DACL admitted this process, the identity gate
        // accepted it, and the log records who it was.
        Assert.Null(response.Error);
        var connected = Assert.Single(
            server.Logger.Entries,
            entry => entry.Event == "ipc.client.connected");
        Assert.NotNull(connected.Message);
        Assert.Contains("sid=S-1-5-", connected.Message);
        Assert.Contains("interactive=yes", connected.Message);
        Assert.Contains("pid=" + Environment.ProcessId, connected.Message);
    }

    [Fact]
    public async Task ConcurrentClients_AreServedWithoutBlockingEachOther()
    {
        await using var server = await RunningIpcServer.StartAsync();

        // Keep clientA open (like the tray heartbeat session) while clientB issues a separate
        // command (like --restore or a parallel action), then reuse clientA afterwards.
        await using var clientA = await server.ConnectAsync();
        var corrA1 = NewCorrelationId();
        await SendAsync(clientA, IpcMessages.Request(corrA1, IpcOperations.Status));
        var respA1 = await ReadEnvelopeAsync(clientA);
        Assert.Equal(corrA1, respA1.CorrelationId);
        Assert.Null(respA1.Error);

        await using var clientB = await server.ConnectAsync();
        var corrB = NewCorrelationId();
        await SendAsync(clientB, IpcMessages.Request(corrB, IpcOperations.Status));
        var respB = await ReadEnvelopeAsync(clientB);
        Assert.Equal(corrB, respB.CorrelationId);
        Assert.Null(respB.Error);

        var corrA2 = NewCorrelationId();
        await SendAsync(clientA, IpcMessages.Request(corrA2, IpcOperations.Status));
        var respA2 = await ReadEnvelopeAsync(clientA);
        Assert.Equal(corrA2, respA2.CorrelationId);
        Assert.Null(respA2.Error);
    }

    [Fact]
    public async Task ConnectionLimit_WaitAndRecoverOnSlotRelease()
    {
        await using var server = await RunningIpcServer.StartAsync(maxConcurrentConnections: 2);

        var client1 = await server.ConnectAsync();
        await SendAsync(client1, IpcMessages.Request(NewCorrelationId(), IpcOperations.Status));
        _ = await ReadEnvelopeAsync(client1);

        await using var client2 = await server.ConnectAsync();
        await SendAsync(client2, IpcMessages.Request(NewCorrelationId(), IpcOperations.Status));
        _ = await ReadEnvelopeAsync(client2);

        // Close one active slot and verify a 3rd client connects cleanly without ERROR_PIPE_BUSY.
        await client1.DisposeAsync();

        await using var client3 = await server.ConnectAsync();
        var corr3 = NewCorrelationId();
        await SendAsync(client3, IpcMessages.Request(corr3, IpcOperations.Status));
        var resp3 = await ReadEnvelopeAsync(client3);
        Assert.Equal(corr3, resp3.CorrelationId);
        Assert.Null(resp3.Error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(17)]
    public void MaxConcurrentConnections_OutOfRangeThrows(int bound)
    {
        var options = new DeviceControl.Service.Windows.Ipc.IpcServerOptions
        {
            PipeName = "DeviceControl.test." + Guid.NewGuid().ToString("N"),
            MaxConcurrentConnections = bound,
        };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new DeviceControl.Service.Windows.Ipc.IpcServerWorker(options));
    }
}
