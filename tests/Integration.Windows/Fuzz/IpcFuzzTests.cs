using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Integration.Windows.Recovery;
using DeviceControl.Integration.Windows.Stress;
using DeviceControl.Service.Windows.Actions;
using Xunit;
using IpcRecordingLogger = DeviceControl.Integration.Windows.Ipc.RecordingLogger;

namespace DeviceControl.Integration.Windows.Fuzz;

/// <summary>
/// Malformed-input fuzzing, framing boundary abuse, and connection-storm resilience tests for
/// <see cref="IpcServerWorker"/>, <see cref="IpcStreamFraming"/>, <see cref="IpcCodec"/>, and
/// <see cref="IpcRequestRouter"/> over real loopback named pipes.
/// </summary>
[Collection(StressCollection.Name)]
public sealed class IpcFuzzTests
{
    private static readonly TimeSpan BoundedIoTimeout = TimeSpan.FromSeconds(5);

    private static string NewCorrelationId() => Guid.NewGuid().ToString("D");

    private static IpcClient NewClient(RunningIpcServer server) =>
        new(
            new IpcClientOptions
            {
                PipeName = server.PipeName,
                ConnectTimeout = TimeSpan.FromSeconds(3),
                RequestTimeout = TimeSpan.FromSeconds(5),
                InitialReconnectDelay = TimeSpan.FromMilliseconds(50),
                MaxReconnectDelay = TimeSpan.FromMilliseconds(200),
                RequirePrivilegedServer = false,
            },
            new IpcRecordingLogger());

    private static byte[] FrameBytes(byte[] body)
    {
        var frame = new byte[IpcProtocol.LengthPrefixBytes + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame.AsSpan(IpcProtocol.LengthPrefixBytes));
        return frame;
    }

    private static async Task<IpcEnvelope> ReadEnvelopeAsync(Stream stream)
    {
        using var timeout = new CancellationTokenSource(BoundedIoTimeout);
        var result = await IpcStreamFraming.ReadAsync(stream, timeout.Token);

        Assert.True(result.IsFrame, "Expected a frame, but read ended with " + result.Status + ".");
        Assert.True(
            result.Decoded!.IsSuccess,
            "Expected a decodable response envelope: " + result.Decoded.Error?.Message);
        return result.Decoded.Envelope!;
    }

    private static async Task AssertClosedAsync(Stream stream)
    {
        using var timeout = new CancellationTokenSource(BoundedIoTimeout);
        try
        {
            var result = await IpcStreamFraming.ReadAsync(stream, timeout.Token);
            Assert.True(
                result.IsEndOfStream,
                "Expected server to close the connection, but read ended with " + result.Status + ".");
        }
        catch (IOException)
        {
            // Pipe reset/broken pipe also indicates the server terminated the connection.
        }
    }

    private static async Task AssertServerHealthyAsync(RunningIpcServer server)
    {
        await using var client = NewClient(server);
        using var timeout = new CancellationTokenSource(BoundedIoTimeout);
        var status = await client.StatusAsync(timeout.Token);
        Assert.True(status.IsSuccess, "Server did not answer status cleanly: " + status.FailureMessage);
        Assert.NotNull(status.Response);
        Assert.Null(status.Response!.Error);
    }

    private static async Task SendRawAndVerifyInSyncStatusAsync(RunningIpcServer server, byte[] rawBody)
    {
        await using var pipe = await server.ConnectAsync();
        await pipe.WriteAsync(FrameBytes(rawBody));
        await pipe.FlushAsync();

        // A malformed frame without a recoverable correlationId leaves the stream in sync
        // without sending a reply; sending a valid status request proves the server stayed
        // alive and parsed the next frame cleanly.
        var followUpId = NewCorrelationId();
        await IpcStreamFraming.WriteAsync(
            pipe,
            IpcMessages.Request(followUpId, IpcOperations.Status),
            CancellationToken.None);

        var response = await ReadEnvelopeAsync(pipe);
        Assert.Equal(followUpId, response.CorrelationId);
        Assert.Equal(IpcOperations.Status, response.Operation);
        Assert.Null(response.Error);
    }

    private static async Task<IpcEnvelope> SendRawAndReadFailureAsync(RunningIpcServer server, string jsonBody)
    {
        await using var pipe = await server.ConnectAsync();
        await pipe.WriteAsync(RawFrames.Frame(jsonBody));
        await pipe.FlushAsync();

        var response = await ReadEnvelopeAsync(pipe);
        Assert.Equal(IpcMessageType.Response, response.MessageType);
        Assert.NotNull(response.Error);
        return response;
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{")]
    [InlineData("{\"type\":\"request\"}garbage")]
    [InlineData("[]")]
    [InlineData("\"hello\"")]
    [InlineData("123")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("{\"protocolVersion\":3,\"correlationId\":\"not-a-guid\",\"messageType\":\"request\",\"operation\":\"status\"}")]
    [InlineData("{\"protocolVersion\":3,}")]
    [InlineData("/* comment */ {\"protocolVersion\":3}")]
    public async Task MalformedJsonFrames_WithoutCorrelationId_AreRefusedAndServerRemainsHealthy(string body)
    {
        await using var server = await RunningIpcServer.StartAsync();

        await SendRawAndVerifyInSyncStatusAsync(server, Encoding.UTF8.GetBytes(body));

        Assert.Contains(
            server.Logger.Entries,
            entry => entry.Event == "ipc.request.refused" && entry.Level >= LogLevel.Warning);
        await AssertServerHealthyAsync(server);
    }

    [Fact]
    public async Task TrailingGarbageAfterValidEnvelope_ReturnsMalformedWithRecoveredCorrelationId()
    {
        await using var server = await RunningIpcServer.StartAsync();
        var correlationId = NewCorrelationId();
        var jsonWithGarbage =
            "{\"protocolVersion\":" + IpcProtocol.Version
            + ",\"correlationId\":\"" + correlationId
            + "\",\"messageType\":\"request\",\"operation\":\"status\"}garbage";

        // Strict JsonSerializer rejects trailing data; ProbeCorrelationId also sees trailing data
        // and returns null, so the connection stays in sync and ignores the bad frame cleanly.
        await SendRawAndVerifyInSyncStatusAsync(server, Encoding.UTF8.GetBytes(jsonWithGarbage));
        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.request.refused");
        await AssertServerHealthyAsync(server);
    }

    [Fact]
    public async Task DeeplyNestedJsonArraysAndObjects_ExceedingMaxDepth_AreRefused()
    {
        await using var server = await RunningIpcServer.StartAsync();

        var depth = IpcProtocol.MaxJsonDepth + 16;
        var deepArray = new string('[', depth) + "1" + new string(']', depth);
        await SendRawAndVerifyInSyncStatusAsync(server, Encoding.UTF8.GetBytes(deepArray));

        var deepObjectPrefix = string.Concat(Enumerable.Repeat("{\"a\":", depth));
        var deepObject = deepObjectPrefix + "1" + new string('}', depth);
        await SendRawAndVerifyInSyncStatusAsync(server, Encoding.UTF8.GetBytes(deepObject));

        // Deep nesting inside payload with a valid top-level correlationId: ProbeOptions also
        // enforces MaxJsonDepth (32), so ProbeCorrelationId cannot recover correlationId and
        // the server skips writing a reply while keeping the stream in sync.
        var deepPayloadEnvelope =
            "{\"protocolVersion\":" + IpcProtocol.Version
            + ",\"correlationId\":\"" + NewCorrelationId()
            + "\",\"messageType\":\"request\",\"operation\":\"heartbeat\",\"payload\":"
            + deepObject + "}";
        await SendRawAndVerifyInSyncStatusAsync(server, Encoding.UTF8.GetBytes(deepPayloadEnvelope));
        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.request.refused");

        await AssertServerHealthyAsync(server);
    }

    [Fact]
    public async Task NullBytesAndControlChars_InJsonStrings_AreRefused()
    {
        await using var server = await RunningIpcServer.StartAsync();

        // Escaped NUL inside correlationId and operation
        var escapedNulId =
            "{\"protocolVersion\":3,\"correlationId\":\"00000000\\u0000-0000-0000-0000-000000000000\","
            + "\"messageType\":\"request\",\"operation\":\"status\"}";
        await SendRawAndVerifyInSyncStatusAsync(server, Encoding.UTF8.GetBytes(escapedNulId));

        // Escaped NUL inside actionId with valid correlationId
        var correlationId = NewCorrelationId();
        var escapedNulOp =
            "{\"protocolVersion\":" + IpcProtocol.Version
            + ",\"correlationId\":\"" + correlationId
            + "\",\"messageType\":\"request\",\"operation\":\"action\","
            + "\"payload\":{\"actionId\":\"camera.off\\u0000\",\"trigger\":\"hotkey\"}}";
        var refusal = await SendRawAndReadFailureAsync(server, escapedNulOp);
        Assert.Equal(IpcErrorCode.Malformed, refusal.Error!.Code);
        Assert.Equal(correlationId, refusal.CorrelationId);

        // Literal unescaped NUL (0x00) and control byte (0x07) inside a JSON string
        var rawControlJson =
            "{\"protocolVersion\":3,\"correlationId\":\"" + NewCorrelationId()
            + "\",\"messageType\":\"request\",\"operation\":\"sta\x00\x07tus\"}";
        await SendRawAndVerifyInSyncStatusAsync(server, Encoding.UTF8.GetBytes(rawControlJson));

        await AssertServerHealthyAsync(server);
    }

    [Theory]
    [InlineData("\"protocolVersion\":\"3\",\"messageType\":\"request\",\"operation\":\"status\"")]
    [InlineData("\"protocolVersion\":true,\"messageType\":\"request\",\"operation\":\"status\"")]
    [InlineData("\"protocolVersion\":3.5,\"messageType\":\"request\",\"operation\":\"status\"")]
    [InlineData("\"protocolVersion\":3,\"messageType\":1,\"operation\":\"status\"")]
    [InlineData("\"protocolVersion\":3,\"messageType\":true,\"operation\":\"status\"")]
    [InlineData("\"protocolVersion\":3,\"messageType\":\"request\",\"operation\":42")]
    [InlineData("\"protocolVersion\":3,\"messageType\":\"request\",\"operation\":[\"status\"]")]
    [InlineData("\"protocolVersion\":3,\"messageType\":\"request\",\"operation\":\"heartbeat\",\"payload\":\"bad\"")]
    [InlineData("\"protocolVersion\":3,\"messageType\":\"request\",\"operation\":\"heartbeat\",\"payload\":123")]
    [InlineData("\"protocolVersion\":3,\"messageType\":\"request\",\"operation\":\"heartbeat\",\"payload\":[]")]
    [InlineData("\"protocolVersion\":3,\"messageType\":\"request\",\"operation\":\"status\",\"unexpected\":1")]
    [InlineData("\"protocolVersion\":3,\"protocolVersion\":3,\"messageType\":\"request\",\"operation\":\"status\"")]
    public async Task WrongJsonPrimitiveTypesAndSchemaViolations_ReturnMalformed(string fragment)
    {
        await using var server = await RunningIpcServer.StartAsync();
        var correlationId = NewCorrelationId();
        var json = "{\"correlationId\":\"" + correlationId + "\"," + fragment + "}";

        var refusal = await SendRawAndReadFailureAsync(server, json);
        Assert.Equal(IpcErrorCode.Malformed, refusal.Error!.Code);
        Assert.Equal(correlationId, refusal.CorrelationId);
    }

    [Fact]
    public async Task NonObjectCorrelationIdAndAliasFieldNames_AreRefused()
    {
        await using var server = await RunningIpcServer.StartAsync();

        // Wrong primitive types for correlationId and alias keys ("version", "type", "op", "id")
        string[] payloads =
        [
            "{\"protocolVersion\":3,\"correlationId\":123,\"messageType\":\"request\",\"operation\":\"status\"}",
            "{\"protocolVersion\":3,\"correlationId\":true,\"messageType\":\"request\",\"operation\":\"status\"}",
            "{\"protocolVersion\":3,\"correlationId\":{},\"messageType\":\"request\",\"operation\":\"status\"}",
            "{\"version\":3,\"id\":\"" + NewCorrelationId() + "\",\"type\":\"request\",\"op\":\"status\"}",
        ];

        foreach (var payload in payloads)
        {
            await SendRawAndVerifyInSyncStatusAsync(server, Encoding.UTF8.GetBytes(payload));
        }

        await AssertServerHealthyAsync(server);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-4096)]
    [InlineData(int.MinValue)]
    [InlineData(IpcProtocol.MaxFrameBytes + 1)]
    [InlineData(IpcProtocol.MaxFrameBytes + 65536)]
    [InlineData(int.MaxValue)]
    public async Task FramingLengthBoundaryAbuse_ClosesConnectionWithoutCrashingOrAllocating(int declaredLength)
    {
        await using var server = await RunningIpcServer.StartAsync();

        await using (var pipe = await server.ConnectAsync())
        {
            await pipe.WriteAsync(RawFrames.PrefixOnly(declaredLength));
            await pipe.FlushAsync();
            await AssertClosedAsync(pipe);
        }

        Assert.Contains(
            server.Logger.Entries,
            entry => entry.Event == "ipc.frame.fatal" && entry.Level >= LogLevel.Warning);
        await AssertServerHealthyAsync(server);
    }

    [Fact]
    public async Task Declared4096BytesWithAbruptEofAfter12Bytes_ClosesCleanly()
    {
        await using var server = await RunningIpcServer.StartAsync();

        await using (var pipe = await server.ConnectAsync())
        {
            var partial = new byte[12];
            BinaryPrimitives.WriteInt32LittleEndian(partial, 4096);
            Encoding.ASCII.GetBytes("{\"protoc").CopyTo(partial.AsSpan(4));

            await pipe.WriteAsync(partial);
            await pipe.FlushAsync();
        }

        await AssertServerHealthyAsync(server);
        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.frame.fatal");
    }

    [Fact]
    public async Task MaxFrameBytesExactBoundary_MalformedJson_DoesNotCrash()
    {
        await using var server = await RunningIpcServer.StartAsync();
        var body = new byte[IpcProtocol.MaxFrameBytes];
        Array.Fill(body, (byte)' ');
        body[0] = (byte)'{';
        body[^1] = (byte)'!';

        await SendRawAndVerifyInSyncStatusAsync(server, body);
        await AssertServerHealthyAsync(server);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task PartialLengthPrefixFollowedByClose_LogsFatalAndServerSurvives(int prefixBytes)
    {
        await using var server = await RunningIpcServer.StartAsync();

        await using (var pipe = await server.ConnectAsync())
        {
            var fullPrefix = RawFrames.PrefixOnly(64);
            await pipe.WriteAsync(fullPrefix.AsMemory(0, prefixBytes));
            await pipe.FlushAsync();
        }

        await AssertServerHealthyAsync(server);
        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.frame.fatal");
    }

    [Fact]
    public async Task ValidHeaderWithTruncatedBodyFollowedByClose_LogsFatalAndServerSurvives()
    {
        await using var server = await RunningIpcServer.StartAsync();

        await using (var pipe = await server.ConnectAsync())
        {
            var prefix = RawFrames.PrefixOnly(256);
            var partialBody = Encoding.UTF8.GetBytes("{\"protocolVersion\":3");
            await pipe.WriteAsync(prefix);
            await pipe.WriteAsync(partialBody);
            await pipe.FlushAsync();
        }

        await AssertServerHealthyAsync(server);
        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.frame.fatal");
    }

    [Fact]
    public async Task OneByteTrickleWriteOfValidStatusFrame_SucceedsCleanly()
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var pipe = await server.ConnectAsync();

        var correlationId = NewCorrelationId();
        var frame = IpcCodec.Encode(IpcMessages.Request(correlationId, IpcOperations.Status));

        for (var i = 0; i < frame.Length; i++)
        {
            await pipe.WriteAsync(frame.AsMemory(i, 1));
            await pipe.FlushAsync();
        }

        var response = await ReadEnvelopeAsync(pipe);
        Assert.Equal(correlationId, response.CorrelationId);
        Assert.Equal(IpcOperations.Status, response.Operation);
        Assert.Null(response.Error);
        Assert.NotNull(response.Payload);
    }

    public static IEnumerable<object[]> InvalidUtf8Payloads()
    {
        yield return [new byte[] { 0xFF }];
        yield return [new byte[] { 0xFE }];
        yield return [new byte[] { 0xC3, 0x28 }];
        yield return [new byte[] { 0xC0, 0xAF }]; // Overlong '/'
        yield return [new byte[] { 0xE0, 0x80, 0xAF }]; // Overlong 3-byte
        yield return [new byte[] { 0xE2, 0x82 }]; // Truncated 3-byte
        yield return [new byte[] { 0xF0, 0x90, 0x80 }]; // Truncated 4-byte
        byte[] embedded =
        [
            .. Encoding.ASCII.GetBytes("{\"protocolVersion\":3,\"correlationId\":\"" + Guid.NewGuid().ToString("D") + "\",\"messageType\":\"request\",\"operation\":\""),
            0xFF,
            0xFE,
            0xC3,
            0x28,
            .. Encoding.ASCII.GetBytes("\"}"),
        ];
        yield return [embedded];
    }

    [Theory]
    [MemberData(nameof(InvalidUtf8Payloads))]
    public async Task InvalidUtf8Sequences_AreRefusedWithoutCrashing(byte[] invalidUtf8)
    {
        await using var server = await RunningIpcServer.StartAsync();

        await using (var pipe = await server.ConnectAsync())
        {
            await pipe.WriteAsync(FrameBytes(invalidUtf8));
            await pipe.FlushAsync();

            // Send a valid status frame afterwards; whether the server replied Malformed first
            // or skipped writing (when correlationId could not be probed), it must stay alive.
            var followUpId = NewCorrelationId();
            await IpcStreamFraming.WriteAsync(
                pipe,
                IpcMessages.Request(followUpId, IpcOperations.Status),
                CancellationToken.None);

            var first = await ReadEnvelopeAsync(pipe);
            if (first.Error is not null)
            {
                Assert.Equal(IpcErrorCode.Malformed, first.Error.Code);
                var second = await ReadEnvelopeAsync(pipe);
                Assert.Equal(followUpId, second.CorrelationId);
                Assert.Null(second.Error);
            }
            else
            {
                Assert.Equal(followUpId, first.CorrelationId);
            }
        }

        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.request.refused");
        await AssertServerHealthyAsync(server);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(99)]
    [InlineData(-1)]
    public async Task WrongProtocolVersions_ReturnProtocolMismatchAndCloseConnection(int version)
    {
        await using var server = await RunningIpcServer.StartAsync();
        await using var pipe = await server.ConnectAsync();

        var correlationId = NewCorrelationId();
        var body =
            "{\"protocolVersion\":" + version
            + ",\"correlationId\":\"" + correlationId
            + "\",\"messageType\":\"request\",\"operation\":\"status\"}";
        await pipe.WriteAsync(RawFrames.Frame(body));
        await pipe.FlushAsync();

        var refusal = await ReadEnvelopeAsync(pipe);
        Assert.Equal(correlationId, refusal.CorrelationId);
        Assert.NotNull(refusal.Error);
        Assert.Equal(IpcErrorCode.ProtocolMismatch, refusal.Error!.Code);

        await AssertClosedAsync(pipe);
        await AssertServerHealthyAsync(server);
    }

    [Theory]
    [InlineData("\"response\"")]
    [InlineData("\"\"")]
    [InlineData("\"event\"")]
    [InlineData("\"ack\"")]
    [InlineData("\"notification\"")]
    [InlineData("1")]
    public async Task InvalidMessageType_ReturnsMalformed(string messageTypeJson)
    {
        await using var server = await RunningIpcServer.StartAsync();
        var correlationId = NewCorrelationId();
        var json =
            "{\"protocolVersion\":" + IpcProtocol.Version
            + ",\"correlationId\":\"" + correlationId
            + "\",\"messageType\":" + messageTypeJson
            + ",\"operation\":\"status\"}";

        var refusal = await SendRawAndReadFailureAsync(server, json);
        Assert.Equal(IpcErrorCode.Malformed, refusal.Error!.Code);
        Assert.Equal(correlationId, refusal.CorrelationId);
    }

    [Fact]
    public async Task MissingWhitespaceHugeAndNonDFormatCorrelationIds_AreRefused()
    {
        await using var server = await RunningIpcServer.StartAsync();
        var hugeId = new string('a', 4096);

        string[] bodies =
        [
            "{\"protocolVersion\":3,\"messageType\":\"request\",\"operation\":\"status\"}",
            "{\"protocolVersion\":3,\"correlationId\":\"\",\"messageType\":\"request\",\"operation\":\"status\"}",
            "{\"protocolVersion\":3,\"correlationId\":\"   \",\"messageType\":\"request\",\"operation\":\"status\"}",
            "{\"protocolVersion\":3,\"correlationId\":\"" + hugeId + "\",\"messageType\":\"request\",\"operation\":\"status\"}",
            "{\"protocolVersion\":3,\"correlationId\":\"00000000000000000000000000000000\",\"messageType\":\"request\",\"operation\":\"status\"}",
            "{\"protocolVersion\":3,\"correlationId\":\"{00000000-0000-0000-0000-000000000000}\",\"messageType\":\"request\",\"operation\":\"status\"}",
        ];

        foreach (var body in bodies)
        {
            await SendRawAndVerifyInSyncStatusAsync(server, Encoding.UTF8.GetBytes(body));
        }

        await AssertServerHealthyAsync(server);
    }

    [Theory]
    [InlineData("", IpcErrorCode.Malformed)]
    [InlineData("   ", IpcErrorCode.Malformed)]
    [InlineData("PING", IpcErrorCode.UnknownOperation)]
    [InlineData("ping", IpcErrorCode.UnknownOperation)]
    [InlineData("Status", IpcErrorCode.UnknownOperation)]
    [InlineData("status ", IpcErrorCode.UnknownOperation)]
    [InlineData("device.cycle", IpcErrorCode.UnknownOperation)]
    [InlineData("shell.exec", IpcErrorCode.UnknownOperation)]
    public async Task UnknownAndBlankOperations_AreRejectedWithExpectedErrorCode(
        string operation,
        IpcErrorCode expectedCode)
    {
        await using var server = await RunningIpcServer.StartAsync();
        var correlationId = NewCorrelationId();
        var json =
            "{\"protocolVersion\":" + IpcProtocol.Version
            + ",\"correlationId\":\"" + correlationId
            + "\",\"messageType\":\"request\",\"operation\":"
            + JsonSerializer.Serialize(operation) + "}";

        var refusal = await SendRawAndReadFailureAsync(server, json);
        Assert.Equal(correlationId, refusal.CorrelationId);
        Assert.Equal(expectedCode, refusal.Error!.Code);
    }

    [Theory]
    [InlineData("../cmd")]
    [InlineData("..\\..\\windows\\system32\\cmd.exe")]
    [InlineData("camera.off & calc")]
    [InlineData("pnputil /enum")]
    [InlineData("camera.off; calc")]
    [InlineData("camera.off|whoami")]
    [InlineData("$(calc)")]
    [InlineData("launch.custom")]
    [InlineData("panic.all")]
    [InlineData("panic.restore")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task PathTraversalShellMetacharacterAndNonDeviceActionIds_ReturnMalformedWithoutInvokingExecutor(
        string actionId)
    {
        var executor = new StubActionExecutor();
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);

        var payload = JsonSerializer.SerializeToElement(
            new IpcActionPayload { ActionId = actionId, Trigger = "hotkey" },
            IpcJson.Options);

        var result = await client.RequestAsync(IpcOperations.Action, payload, CancellationToken.None);

        Assert.True(result.IsAnswered);
        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.ServiceError!.Code);
        Assert.Empty(executor.Invocations);
    }

    [Theory]
    [InlineData("mic.off")]
    [InlineData("mic.on")]
    [InlineData("mic.toggle")]
    [InlineData("bluetooth.off")]
    [InlineData("bluetooth.on")]
    [InlineData("bluetooth.toggle")]
    public async Task NonServiceDeviceActions_ReturnUnavailableWithoutInvokingExecutor(string actionId)
    {
        var executor = new StubActionExecutor();
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);

        var payload = JsonSerializer.SerializeToElement(
            new IpcActionPayload { ActionId = actionId, Trigger = "hotkey" },
            IpcJson.Options);

        var result = await client.RequestAsync(IpcOperations.Action, payload, CancellationToken.None);

        Assert.True(result.IsAnswered);
        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Unavailable, result.ServiceError!.Code);
        Assert.Empty(executor.Invocations);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Hotkey")]
    [InlineData("HOTKEY")]
    [InlineData("hot key")]
    [InlineData("hot_key")]
    [InlineData("hot--key")]
    [InlineData("-hotkey")]
    [InlineData("hotkey-")]
    [InlineData("hotkey & calc")]
    [InlineData("hotkey\ncmd")]
    public async Task InvalidActionTriggers_ReturnMalformedWithoutInvokingExecutor(string trigger)
    {
        var executor = new StubActionExecutor();
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);

        var payload = JsonSerializer.SerializeToElement(
            new IpcActionPayload { ActionId = "camera.off", Trigger = trigger },
            IpcJson.Options);

        var result = await client.RequestAsync(IpcOperations.Action, payload, CancellationToken.None);

        Assert.True(result.IsAnswered);
        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.ServiceError!.Code);
        Assert.Empty(executor.Invocations);
    }

    [Fact]
    public async Task OverlongActionTrigger_ReturnsMalformed()
    {
        var executor = new StubActionExecutor();
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);

        var overlong = new string('a', IpcActionRules.MaxTriggerLength + 1);
        var payload = JsonSerializer.SerializeToElement(
            new IpcActionPayload { ActionId = "camera.off", Trigger = overlong },
            IpcJson.Options);

        var result = await client.RequestAsync(IpcOperations.Action, payload, CancellationToken.None);

        Assert.True(result.IsAnswered);
        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.ServiceError!.Code);
        Assert.Empty(executor.Invocations);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"mic\"")]
    [InlineData("123")]
    [InlineData("{}")]
    [InlineData("{\"actionId\":\"mic.off\",\"mechanism\":\"mic\",\"priorState\":\"unmuted\"}")]
    [InlineData("{\"actionId\":\"mic.off\",\"mechanism\":\"mic\",\"priorState\":\"unmuted\",\"restoreRequired\":true,\"extra\":1}")]
    [InlineData("{\"actionId\":\"mic.off\",\"mechanism\":\"mic\",\"priorState\":\"unmuted\",\"restoreRequired\":\"true\"}")]
    [InlineData("{\"actionId\":\"mic.off\",\"mechanism\":\"mic\",\"priorState\":\"unmuted\",\"restoreRequired\":1}")]
    [InlineData("{\"actionId\":\"mic.off\",\"mechanism\":\"../mic\",\"priorState\":\"unmuted\",\"restoreRequired\":true}")]
    [InlineData("{\"actionId\":\"mic.off\",\"mechanism\":\"MIC\",\"priorState\":\"unmuted\",\"restoreRequired\":true}")]
    [InlineData("{\"actionId\":\"mic.off\",\"mechanism\":\"mic;calc\",\"priorState\":\"unmuted\",\"restoreRequired\":true}")]
    [InlineData("{\"actionId\":\"mic.off\",\"mechanism\":\"mic--1\",\"priorState\":\"unmuted\",\"restoreRequired\":true}")]
    [InlineData("{\"actionId\":\"mic.off\",\"mechanism\":\"mic\",\"priorState\":\"UNMUTED\",\"restoreRequired\":true}")]
    [InlineData("{\"actionId\":\"mic.off\",\"mechanism\":\"mic\",\"priorState\":\"unmuted & calc\",\"restoreRequired\":true}")]
    [InlineData("{\"actionId\":\"mic.off\",\"mechanism\":\"mic\",\"priorState\":\"\",\"restoreRequired\":true}")]
    public async Task InvalidRecordPayloads_ReturnMalformedAndDoNotMutateState(string payloadJson)
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await using var server = await RunningIpcServer.StartAsync(recovery: () => harness.Coordinator);

        var correlationId = NewCorrelationId();
        var envelopeJson =
            "{\"protocolVersion\":" + IpcProtocol.Version
            + ",\"correlationId\":\"" + correlationId
            + "\",\"messageType\":\"request\",\"operation\":\"record\",\"payload\":" + payloadJson + "}";

        var refusal = await SendRawAndReadFailureAsync(server, envelopeJson);
        Assert.Equal(IpcErrorCode.Malformed, refusal.Error!.Code);
        Assert.Equal(correlationId, refusal.CorrelationId);
        Assert.False(harness.Coordinator.Snapshot().RestorePending);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task InvalidHeartbeatAndRestorePayloads_ReturnMalformed()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await using var server = await RunningIpcServer.StartAsync(recovery: () => harness.Coordinator);

        string[] badRequests =
        [
            "{\"protocolVersion\":3,\"correlationId\":\"" + NewCorrelationId() + "\",\"messageType\":\"request\",\"operation\":\"heartbeat\"}",
            "{\"protocolVersion\":3,\"correlationId\":\"" + NewCorrelationId() + "\",\"messageType\":\"request\",\"operation\":\"heartbeat\",\"payload\":{\"appInstanceId\":\"not-a-guid\"}}",
            "{\"protocolVersion\":3,\"correlationId\":\"" + NewCorrelationId() + "\",\"messageType\":\"request\",\"operation\":\"heartbeat\",\"payload\":{\"appInstanceId\":\"" + Guid.NewGuid() + "\",\"extra\":1}}",
            "{\"protocolVersion\":3,\"correlationId\":\"" + NewCorrelationId() + "\",\"messageType\":\"request\",\"operation\":\"restore\",\"payload\":{}}",
            "{\"protocolVersion\":3,\"correlationId\":\"" + NewCorrelationId() + "\",\"messageType\":\"request\",\"operation\":\"restore\",\"payload\":\"now\"}",
        ];

        foreach (var bad in badRequests)
        {
            var refusal = await SendRawAndReadFailureAsync(server, bad);
            Assert.Equal(IpcErrorCode.Malformed, refusal.Error!.Code);
        }

        await AssertServerHealthyAsync(server);
    }

    [Fact]
    public async Task SeededDeterministicFuzzCampaign_NeverCrashesOrHangsServer()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        var executor = new StubActionExecutor();

        await using var server = await RunningIpcServer.StartAsync(
            idleTimeout: TimeSpan.FromMilliseconds(200),
            recovery: () => harness.Coordinator,
            actions: () => executor);

        var rng = new Random(20261125);
        const int iterations = 120;

        for (var i = 0; i < iterations; i++)
        {
            var fuzzedFrame = GenerateDeterministicFuzzFrame(rng, i);

            await using var pipe = await server.ConnectAsync();
            await pipe.WriteAsync(fuzzedFrame);
            await pipe.FlushAsync();

            using var readTimeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try
            {
                var read = await IpcStreamFraming.ReadAsync(pipe, readTimeout.Token);
                if (read.IsFrame)
                {
                    Assert.True(read.Decoded!.IsSuccess);
                    var reply = read.Decoded.Envelope!;
                    Assert.Equal(IpcMessageType.Response, reply.MessageType);
                    Assert.NotNull(reply.Error);
                }
                else
                {
                    Assert.True(read.IsEndOfStream || read.IsFatal);
                }
            }
            catch (OperationCanceledException)
            {
                // Expected when a fuzzed frame is a syntactically valid non-fatal frame with no
                // recoverable correlationId (the server skips writing and awaits idle timeout).
            }
            catch (IOException)
            {
                // Expected when the server closes/resets on fatal framing corruption.
            }
        }

        Assert.DoesNotContain(
            server.Logger.Entries,
            entry => entry.Event == "ipc.listener.failed");
        Assert.Empty(executor.Invocations);
        await AssertServerHealthyAsync(server);
    }

    [Fact]
    public async Task ClientDisconnectWhileQueuedForSlot_DoesNotStopListener()
    {
        await using var server = await RunningIpcServer.StartAsync(maxConcurrentConnections: 1);

        // Occupy the single concurrent slot so the spare pipe instance waits in listening state.
        var client1 = await server.ConnectAsync();
        await IpcStreamFraming.WriteAsync(
            client1,
            IpcMessages.Request(NewCorrelationId(), IpcOperations.Status),
            CancellationToken.None);
        _ = await ReadEnvelopeAsync(client1);

        // Connect a second client into the spare listening pipe and immediately close it
        // before the server returns to WaitForConnectionAsync.
        await using (var client2 = await server.ConnectAsync())
        {
        }

        // Release slot 1 and verify the listener survives and serves client3.
        await client1.DisposeAsync();
        await Task.Delay(50);

        Assert.DoesNotContain(
            server.Logger.Entries,
            entry => entry.Event == "ipc.listener.failed");
        await AssertServerHealthyAsync(server);
    }

    [Fact]
    public async Task ConcurrentAbusiveConnectionStorm_ReleasesAllSlotsAndPreservesLegitimateTraffic()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        const int maxConcurrentConnections = 6;
        await using var server = await RunningIpcServer.StartAsync(
            idleTimeout: TimeSpan.FromMilliseconds(250),
            recovery: () => harness.Coordinator,
            maxConcurrentConnections: maxConcurrentConnections);

        var rng = new Random(20261125);
        const int workerCount = maxConcurrentConnections * 2;
        const int roundsPerWorker = 4;
        const int stormClients = workerCount * roundsPerWorker;
        var payloads = Enumerable.Range(0, stormClients)
            .Select(i => GenerateStormPayload(rng, i))
            .ToArray();

        // Use dedicated LongRunning threads with synchronous Connect so in-process NamedPipeClientStream
        // WaitNamedPipe waits cannot starve the shared .NET ThreadPool that hosts the in-process test server.
        var workerTasks = Enumerable.Range(0, workerCount)
            .Select(workerIndex => Task.Factory.StartNew(
                () =>
                {
                    for (var round = 0; round < roundsPerWorker; round++)
                    {
                        var payload = payloads[workerIndex + (round * workerCount)];
                        using var pipe = new NamedPipeClientStream(
                            ".",
                            server.PipeName,
                            PipeDirection.InOut,
                            PipeOptions.None);
                        pipe.Connect(10_000);

                        if (payload.Length == 0)
                        {
                            continue;
                        }

                        try
                        {
                            if (payload.Length > 8 && payload[0] % 2 == 0)
                            {
                                var split = payload.Length / 2;
                                pipe.Write(payload, 0, split);
                                pipe.Flush();
                                Thread.Sleep(5);
                                pipe.Write(payload, split, payload.Length - split);
                            }
                            else
                            {
                                pipe.Write(payload, 0, payload.Length);
                            }

                            pipe.Flush();
                        }
                        catch (IOException)
                        {
                            // Server is expected to close/reset pipes carrying fatal framing violations.
                        }
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default))
            .ToArray();

        await Task.WhenAll(workerTasks).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.DoesNotContain(
            server.Logger.Entries,
            entry => entry.Event == "ipc.listener.failed");

        // Verify legitimate IpcClient status, heartbeat, record, and restore succeed within bounded time.
        using var opTimeout = new CancellationTokenSource(BoundedIoTimeout);
        await using var client = NewClient(server);

        var status = await client.StatusAsync(opTimeout.Token);
        Assert.True(status.IsSuccess, "Status failed after storm: " + status.FailureMessage);

        var heartbeatPayload = JsonSerializer.SerializeToElement(
            new IpcHeartbeatPayload { AppInstanceId = Guid.NewGuid() },
            IpcJson.Options);
        var heartbeat = await client.RequestAsync(IpcOperations.Heartbeat, heartbeatPayload, opTimeout.Token);
        Assert.True(heartbeat.IsSuccess, "Heartbeat failed after storm: " + heartbeat.FailureMessage);

        var recordPayload = JsonSerializer.SerializeToElement(
            new IpcRecordPayload
            {
                ActionId = "mic.off",
                Mechanism = "mic",
                PriorState = "unmuted",
                RestoreRequired = true,
            },
            IpcJson.Options);
        var record = await client.RequestAsync(IpcOperations.Record, recordPayload, opTimeout.Token);
        Assert.True(record.IsSuccess, "Record failed after storm: " + record.FailureMessage);

        var restore = await client.RequestAsync(IpcOperations.Restore, payload: null, opTimeout.Token);
        Assert.True(restore.IsSuccess, "Restore failed after storm: " + restore.FailureMessage);
        Assert.True(IpcPayload.TryRead(restore.Response!.Payload, out IpcRestoreResultPayload? restored, out _));
        Assert.Equal(1, restored!.Restored);
        Assert.Equal(0, restored.Remaining);

        await client.DisposeAsync();

        // Prove zero semaphore slot leaks: all MaxConcurrentConnections (6) slots can connect
        // simultaneously and serve status cleanly.
        var concurrentPipes = new List<NamedPipeClientStream>(maxConcurrentConnections);
        try
        {
            for (var i = 0; i < maxConcurrentConnections; i++)
            {
                concurrentPipes.Add(await server.ConnectAsync(opTimeout.Token));
            }

            foreach (var pipe in concurrentPipes)
            {
                var id = NewCorrelationId();
                await IpcStreamFraming.WriteAsync(
                    pipe,
                    IpcMessages.Request(id, IpcOperations.Status),
                    opTimeout.Token);
                var reply = await ReadEnvelopeAsync(pipe);
                Assert.Equal(id, reply.CorrelationId);
                Assert.Null(reply.Error);
            }
        }
        finally
        {
            foreach (var pipe in concurrentPipes)
            {
                await pipe.DisposeAsync();
            }
        }
    }

    private static byte[] GenerateDeterministicFuzzFrame(Random rng, int index)
    {
        switch (index % 6)
        {
            case 0:
                // Random binary payload with valid length prefix.
                var len = rng.Next(1, 256);
                var body = new byte[len];
                rng.NextBytes(body);
                return FrameBytes(body);

            case 1:
                // Mutate a valid JSON request envelope by flipping bytes or injecting control chars.
                var id = NewCorrelationId();
                var baseline = Encoding.UTF8.GetBytes(
                    "{\"protocolVersion\":3,\"correlationId\":\"" + id
                    + "\",\"messageType\":\"request\",\"operation\":\"status\"}");
                var mutations = rng.Next(1, 5);
                for (var m = 0; m < mutations; m++)
                {
                    var pos = rng.Next(0, baseline.Length);
                    baseline[pos] = (byte)(rng.Next(0, 2) == 0 ? 0x00 : rng.Next(1, 256));
                }

                // Force failure even if random bytes hit harmless whitespace by injecting unknown field or bad byte.
                if (baseline[^1] == '}')
                {
                    baseline[^1] = (byte)'!';
                }

                return FrameBytes(baseline);

            case 2:
                // Hostile declared length prefix (negative, zero, or oversized).
                int[] hostileLengths = [0, -1, int.MinValue, IpcProtocol.MaxFrameBytes + 1, int.MaxValue];
                return RawFrames.PrefixOnly(hostileLengths[rng.Next(hostileLengths.Length)]);

            case 3:
                // Truncated header or declared body > actual bytes sent.
                var declared = rng.Next(32, 1024);
                var actual = rng.Next(1, 16);
                var truncated = new byte[IpcProtocol.LengthPrefixBytes + actual];
                BinaryPrimitives.WriteInt32LittleEndian(truncated, declared);
                rng.NextBytes(truncated.AsSpan(IpcProtocol.LengthPrefixBytes));
                return truncated;

            case 4:
                // Protocol version / unknown op / bad actionId fuzzing with valid correlationId.
                var cid = NewCorrelationId();
                var badVersion = rng.Next(-5, 10);
                if (badVersion == IpcProtocol.Version)
                {
                    badVersion = IpcProtocol.Version + 1;
                }

                var json =
                    "{\"protocolVersion\":" + badVersion
                    + ",\"correlationId\":\"" + cid
                    + "\",\"messageType\":\"request\",\"operation\":\"action\","
                    + "\"payload\":{\"actionId\":\"../" + rng.Next(1000) + "\",\"trigger\":\"BAD!\"}}";
                return RawFrames.Frame(json);

            default:
                // Invalid UTF-8 sequences inside a JSON-like wrapper.
                var prefix = Encoding.ASCII.GetBytes(
                    "{\"protocolVersion\":3,\"correlationId\":\"" + NewCorrelationId()
                    + "\",\"messageType\":\"request\",\"operation\":\"");
                var badUtf8 = new byte[] { 0xFF, 0xFE, 0xC3, 0x28, 0xE0, 0x80 };
                var suffix = Encoding.ASCII.GetBytes("\"}");
                var combined = new byte[prefix.Length + badUtf8.Length + suffix.Length];
                prefix.CopyTo(combined, 0);
                badUtf8.CopyTo(combined, prefix.Length);
                suffix.CopyTo(combined, prefix.Length + badUtf8.Length);
                return FrameBytes(combined);
        }
    }

    private static byte[] GenerateStormPayload(Random rng, int index)
    {
        return (index % 5) switch
        {
            0 => [], // Instant disconnect
            1 => RawFrames.PrefixOnly(IpcProtocol.MaxFrameBytes + rng.Next(1, 10000)),
            2 => RawFrames.PrefixOnly(rng.Next(1, 4) == 1 ? 0 : -rng.Next(1, 1000)),
            3 => GenerateDeterministicFuzzFrame(rng, index),
            _ => RawFrames.Frame(
                "{\"protocolVersion\":" + (IpcProtocol.Version + 1)
                + ",\"correlationId\":\"" + NewCorrelationId()
                + "\",\"messageType\":\"request\",\"operation\":\"status\"}"),
        };
    }

    private sealed class StubActionExecutor : IActionCommandExecutor
    {
        public List<ActionCommand> Invocations { get; } = [];

        public bool CanExecute(string actionId) =>
            actionId.StartsWith("camera.", StringComparison.Ordinal)
            || actionId.StartsWith("wifi.", StringComparison.Ordinal)
            || actionId.StartsWith("ethernet.", StringComparison.Ordinal);

        public ValueTask<ActionCommandOutcome> ExecuteAsync(
            ActionCommand command,
            CancellationToken cancellationToken)
        {
            Invocations.Add(command);
            return ValueTask.FromResult(new ActionCommandOutcome
            {
                Mechanism = "stub",
                Result = new ActionHandlerResult { Status = ActionStatus.Ok },
            });
        }
    }
}
