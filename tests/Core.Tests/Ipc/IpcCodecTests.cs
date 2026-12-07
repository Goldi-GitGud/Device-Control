using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using DeviceControl.Core.Ipc;
using Xunit;

namespace DeviceControl.Core.Tests.Ipc;

public sealed class IpcCodecTests
{
    private static IpcEnvelope StatusRequest(string correlationId = IpcTestFrames.CorrelationId) => new()
    {
        ProtocolVersion = IpcProtocol.Version,
        CorrelationId = correlationId,
        MessageType = IpcMessageType.Request,
        Operation = IpcOperations.Status,
    };

    [Fact]
    public void EncodeThenDecode_RoundTripsARequest()
    {
        var original = StatusRequest();

        var result = IpcCodec.Decode(IpcCodec.Encode(original));

        Assert.True(result.IsSuccess);
        var decoded = Assert.IsType<IpcEnvelope>(result.Envelope);
        Assert.Equal(IpcProtocol.Version, decoded.ProtocolVersion);
        Assert.Equal(original.CorrelationId, decoded.CorrelationId);
        Assert.Equal(IpcMessageType.Request, decoded.MessageType);
        Assert.Equal(IpcOperations.Status, decoded.Operation);
        Assert.Null(decoded.Payload);
        Assert.Null(decoded.Error);
    }

    [Fact]
    public void EncodeThenDecode_RoundTripsAResponseWithAStatusPayload()
    {
        var startedAt = new DateTimeOffset(2026, 10, 31, 7, 30, 0, TimeSpan.Zero);
        var original = new IpcEnvelope
        {
            ProtocolVersion = IpcProtocol.Version,
            CorrelationId = IpcTestFrames.CorrelationId,
            MessageType = IpcMessageType.Response,
            Operation = IpcOperations.Status,
            Payload = JsonSerializer.SerializeToElement(
                new IpcStatusPayload { ServiceProcessId = 4242, StartedAtUtc = startedAt },
                IpcJson.Options),
        };

        var result = IpcCodec.Decode(IpcCodec.Encode(original));

        Assert.True(result.IsSuccess);
        var payload = Assert.IsType<IpcStatusPayload>(
            JsonSerializer.Deserialize<IpcStatusPayload>(result.Envelope!.Payload!.Value, IpcJson.Options));
        Assert.Equal(4242, payload.ServiceProcessId);
        Assert.Equal(startedAt, payload.StartedAtUtc);
    }

    [Fact]
    public void EncodeThenDecode_RoundTripsAResponseWithAnError()
    {
        var original = new IpcEnvelope
        {
            ProtocolVersion = IpcProtocol.Version,
            CorrelationId = IpcTestFrames.CorrelationId,
            MessageType = IpcMessageType.Response,
            Error = new IpcError
            {
                Code = IpcErrorCode.Unavailable,
                Message = "heartbeat is reserved",
                Detail = "M2-5",
            },
        };

        var result = IpcCodec.Decode(IpcCodec.Encode(original));

        Assert.True(result.IsSuccess);
        var decoded = result.Envelope!;
        Assert.Null(decoded.Payload);
        Assert.Equal(IpcErrorCode.Unavailable, decoded.Error!.Code);
        Assert.Equal("heartbeat is reserved", decoded.Error.Message);
        Assert.Equal("M2-5", decoded.Error.Detail);
    }

    [Fact]
    public void Encode_ProducesTheFrozenWireShape()
    {
        var frame = IpcCodec.Encode(StatusRequest());
        var body = Encoding.UTF8.GetString(
            frame,
            IpcProtocol.LengthPrefixBytes,
            frame.Length - IpcProtocol.LengthPrefixBytes);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        // The version is a tripwire: a protocol change must be a deliberate edit here too.
        // 1: M2-2 baseline, 2: record, 3: action, 4: target selector & persistence.
        Assert.Equal(4, root.GetProperty("protocolVersion").GetInt32());
        Assert.Equal(IpcTestFrames.CorrelationId, root.GetProperty("correlationId").GetString());
        Assert.Equal("request", root.GetProperty("messageType").GetString());
        Assert.Equal("status", root.GetProperty("operation").GetString());
        Assert.False(root.TryGetProperty("payload", out _));
        Assert.False(root.TryGetProperty("error", out _));
    }

    [Fact]
    public void Encode_ThrowsWhenAResponseCarriesAPayloadAndAnError()
    {
        var envelope = new IpcEnvelope
        {
            ProtocolVersion = IpcProtocol.Version,
            CorrelationId = IpcTestFrames.CorrelationId,
            MessageType = IpcMessageType.Response,
            Payload = JsonSerializer.SerializeToElement(new { ok = true }),
            Error = new IpcError { Code = IpcErrorCode.Internal, Message = "boom" },
        };

        Assert.Throws<ArgumentException>(() => IpcCodec.Encode(envelope));
    }

    [Fact]
    public void Encode_ThrowsForAnEnvelopeTheDecoderWouldReject()
    {
        var envelope = new IpcEnvelope
        {
            ProtocolVersion = IpcProtocol.Version,
            CorrelationId = IpcTestFrames.CorrelationId,
            MessageType = IpcMessageType.Request,
            Operation = "delete-everything",
        };

        Assert.Throws<ArgumentException>(() => IpcCodec.Encode(envelope));
    }

    [Fact]
    public void Encode_ThrowsForANullEnvelope()
    {
        Assert.Throws<ArgumentNullException>(() => IpcCodec.Encode(null!));
    }

    [Fact]
    public void Decode_RejectsAnUnknownMember()
    {
        var result = IpcCodec.Decode(
            IpcTestFrames.Frame(IpcTestFrames.Request(extraMembers: "\"unexpected\":1")));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsADuplicateMember()
    {
        // A hostile frame could send two "operation" values and hope the server takes the
        // second while a reviewer reads the first. Ambiguity is a refusal, not a preference.
        var body = "{\"protocolVersion\":" + IpcProtocol.Version + ",\"correlationId\":\"" + IpcTestFrames.CorrelationId
            + "\",\"messageType\":\"request\",\"operation\":\"status\",\"operation\":\"reset\"}";

        var result = IpcCodec.Decode(IpcTestFrames.Frame(body));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsAMissingRequiredMember()
    {
        var body = "{\"protocolVersion\":" + IpcProtocol.Version
            + ",\"messageType\":\"request\",\"operation\":\"status\"}";

        var result = IpcCodec.Decode(IpcTestFrames.Frame(body));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsPascalCasePropertyNames()
    {
        var body = "{\"ProtocolVersion\":1,\"CorrelationId\":\"" + IpcTestFrames.CorrelationId
            + "\",\"MessageType\":\"request\",\"Operation\":\"status\"}";

        var result = IpcCodec.Decode(IpcTestFrames.Frame(body));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsNumericEnums()
    {
        var body = "{\"protocolVersion\":" + IpcProtocol.Version + ",\"correlationId\":\"" + IpcTestFrames.CorrelationId
            + "\",\"messageType\":1,\"operation\":\"status\"}";

        var result = IpcCodec.Decode(IpcTestFrames.Frame(body));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsAnUnknownEnumName()
    {
        var body = "{\"protocolVersion\":" + IpcProtocol.Version + ",\"correlationId\":\"" + IpcTestFrames.CorrelationId
            + "\",\"messageType\":\"poll\",\"operation\":\"status\"}";

        var result = IpcCodec.Decode(IpcTestFrames.Frame(body));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsAComment()
    {
        var body = "{\"protocolVersion\":2,/* no */\"correlationId\":\"" + IpcTestFrames.CorrelationId
            + "\",\"messageType\":\"request\",\"operation\":\"status\"}";

        var result = IpcCodec.Decode(IpcTestFrames.Frame(body));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsATrailingComma()
    {
        var body = "{\"protocolVersion\":" + IpcProtocol.Version + ",\"correlationId\":\"" + IpcTestFrames.CorrelationId
            + "\",\"messageType\":\"request\",\"operation\":\"status\",}";

        var result = IpcCodec.Decode(IpcTestFrames.Frame(body));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsADifferentProtocolVersion()
    {
        var body = "{\"protocolVersion\":" + (IpcProtocol.Version + 1)
            + ",\"correlationId\":\"" + IpcTestFrames.CorrelationId
            + "\",\"messageType\":\"request\",\"operation\":\"status\"}";

        var result = IpcCodec.Decode(IpcTestFrames.Frame(body));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.ProtocolMismatch, result.Error!.Code);
        Assert.Equal(IpcTestFrames.CorrelationId, result.CorrelationId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("0f8fad5bd9cb469fa16570867728950e")]
    [InlineData("{0f8fad5b-d9cb-469f-a165-70867728950e}")]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950")]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e ")]
    public void Decode_RejectsACorrelationIdThatIsNotGuidDAndDoesNotEchoIt(string correlationId)
    {
        var result = IpcCodec.Decode(
            IpcTestFrames.Frame(IpcTestFrames.Request(correlationId: correlationId)));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);

        // Never hand a responder an id that Encode would reject.
        Assert.Null(result.CorrelationId);
    }

    [Fact]
    public void Decode_RejectsAnUnknownOperation()
    {
        var result = IpcCodec.Decode(
            IpcTestFrames.Frame(IpcTestFrames.Request(operation: "delete-everything")));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.UnknownOperation, result.Error!.Code);
    }

    [Theory]
    [InlineData("heartbeat")]
    [InlineData("restore")]
    [InlineData("syncPersistence")]
    public void Decode_AcceptsAReservedOperation(string operation)
    {
        var result = IpcCodec.Decode(IpcTestFrames.Frame(IpcTestFrames.Request(operation: operation)));

        Assert.True(result.IsSuccess);
        Assert.Equal(operation, result.Envelope!.Operation);
    }

    [Fact]
    public void Decode_RejectsARequestCarryingAnError()
    {
        var result = IpcCodec.Decode(
            IpcTestFrames.Frame(
                IpcTestFrames.Request(extraMembers: "\"error\":{\"code\":\"internal\",\"message\":\"boom\"}")));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsAResponseCarryingAPayloadAndAnError()
    {
        var result = IpcCodec.Decode(
            IpcTestFrames.Frame(
                IpcTestFrames.Response("\"payload\":{},\"error\":{\"code\":\"internal\",\"message\":\"boom\"}")));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsAnErrorWithABlankMessage()
    {
        var result = IpcCodec.Decode(
            IpcTestFrames.Frame(
                IpcTestFrames.Response("\"error\":{\"code\":\"internal\",\"message\":\"   \"}")));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsAnUnknownErrorCode()
    {
        var result = IpcCodec.Decode(
            IpcTestFrames.Frame(
                IpcTestFrames.Response("\"error\":{\"code\":\"bogus\",\"message\":\"boom\"}")));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsNestingDeeperThanTheLimit()
    {
        var nested = string.Concat(Enumerable.Repeat("{\"a\":", 40)) + "1" + new string('}', 40);
        var body = "{\"protocolVersion\":" + IpcProtocol.Version + ",\"correlationId\":\"" + IpcTestFrames.CorrelationId
            + "\",\"messageType\":\"request\",\"operation\":\"status\",\"payload\":" + nested + "}";

        var result = IpcCodec.Decode(IpcTestFrames.Frame(body));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RecoversTheCorrelationIdFromAMalformedBody()
    {
        var result = IpcCodec.Decode(
            IpcTestFrames.Frame(IpcTestFrames.Request(extraMembers: "\"unexpected\":1")));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
        Assert.Equal(IpcTestFrames.CorrelationId, result.CorrelationId);
    }

    [Fact]
    public void Decode_ReportsNoCorrelationIdWhenTheBodyIsNotJson()
    {
        var result = IpcCodec.Decode(IpcTestFrames.Frame("this is not json"));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
        Assert.Null(result.CorrelationId);
    }

    [Fact]
    public void Decode_RejectsAFrameShorterThanThePrefix()
    {
        var result = IpcCodec.Decode(new byte[] { 0x01, 0x00 });

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Decode_RejectsANonPositiveDeclaredLength(int declared)
    {
        var result = IpcCodec.Decode(IpcTestFrames.PrefixOnly(declared));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsAnOversizedDeclaredLength()
    {
        var result = IpcCodec.Decode(IpcTestFrames.PrefixOnly(IpcProtocol.MaxFrameBytes + 1));

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Oversized, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsADeclaredLengthThatDoesNotMatchTheBody()
    {
        var frame = IpcTestFrames.Frame(IpcTestFrames.Request());
        var declared = BinaryPrimitives.ReadInt32LittleEndian(frame) + 1;
        var crafted = new byte[frame.Length];
        BinaryPrimitives.WriteInt32LittleEndian(crafted, declared);
        frame.AsSpan(IpcProtocol.LengthPrefixBytes).CopyTo(crafted.AsSpan(IpcProtocol.LengthPrefixBytes));

        var result = IpcCodec.Decode(crafted);

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }

    [Fact]
    public void Decode_RejectsAnEmptyBody()
    {
        var result = IpcCodec.DecodeBody(ReadOnlySpan<byte>.Empty);

        Assert.False(result.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, result.Error!.Code);
    }
}
