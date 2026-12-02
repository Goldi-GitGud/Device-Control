using System.Buffers.Binary;
using System.Text.Json;

namespace DeviceControl.Core.Ipc;

public static class IpcCodec
{
    public static byte[] Encode(IpcEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (Validate(envelope) is { } violation)
        {
            throw new ArgumentException(
                "Envelope violates the protocol contract: " + violation.Message,
                nameof(envelope));
        }

        var body = JsonSerializer.SerializeToUtf8Bytes(envelope, IpcJson.Options);
        if (body.Length > IpcProtocol.MaxFrameBytes)
        {
            throw new ArgumentException(
                "Serialized body is " + body.Length + " bytes; the limit is " + IpcProtocol.MaxFrameBytes + ".",
                nameof(envelope));
        }

        var frame = new byte[IpcProtocol.LengthPrefixBytes + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame.AsSpan(IpcProtocol.LengthPrefixBytes));
        return frame;
    }

    public static IpcDecodeResult Decode(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < IpcProtocol.LengthPrefixBytes)
        {
            return IpcDecodeResult.Failure(
                IpcErrorCode.Malformed,
                "Frame is shorter than the " + IpcProtocol.LengthPrefixBytes + "-byte length prefix.");
        }

        var declared = BinaryPrimitives.ReadInt32LittleEndian(frame[..IpcProtocol.LengthPrefixBytes]);
        if (declared <= 0)
        {
            return IpcDecodeResult.Failure(
                IpcErrorCode.Malformed,
                "Frame declared a non-positive body length.");
        }

        if (declared > IpcProtocol.MaxFrameBytes)
        {
            return IpcDecodeResult.Failure(
                IpcErrorCode.Oversized,
                "Frame declared " + declared + " bytes; the limit is " + IpcProtocol.MaxFrameBytes + ".");
        }

        var body = frame[IpcProtocol.LengthPrefixBytes..];
        if (body.Length != declared)
        {
            return IpcDecodeResult.Failure(
                IpcErrorCode.Malformed,
                "Frame declared " + declared + " bytes but carried " + body.Length + ".");
        }

        return DecodeBody(body);
    }

    public static IpcDecodeResult DecodeBody(ReadOnlySpan<byte> body)
    {
        if (body.IsEmpty)
        {
            return IpcDecodeResult.Failure(IpcErrorCode.Malformed, "Frame carried an empty body.");
        }

        IpcEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<IpcEnvelope>(body, IpcJson.Options);
        }
        catch (JsonException exception)
        {
            return IpcDecodeResult.Failure(
                IpcErrorCode.Malformed,
                "Body is not a valid protocol envelope" + PathSuffix(exception) + ".",
                ProbeCorrelationId(body));
        }
        catch (NotSupportedException)
        {
            return IpcDecodeResult.Failure(
                IpcErrorCode.Malformed,
                "Body uses a JSON shape this build does not support.",
                ProbeCorrelationId(body));
        }

        if (envelope is null)
        {
            return IpcDecodeResult.Failure(
                IpcErrorCode.Malformed,
                "Body carried no envelope.",
                ProbeCorrelationId(body));
        }

        if (envelope.ProtocolVersion != IpcProtocol.Version)
        {
            return IpcDecodeResult.Failure(
                IpcErrorCode.ProtocolMismatch,
                "Protocol version " + envelope.ProtocolVersion + " is not supported; this build speaks version "
                    + IpcProtocol.Version + ".",
                RecoverableCorrelationId(envelope.CorrelationId));
        }

        if (Validate(envelope) is { } violation)
        {
            return IpcDecodeResult.Failure(violation, RecoverableCorrelationId(envelope.CorrelationId));
        }

        return IpcDecodeResult.Success(envelope);
    }

    internal static IpcError? Validate(IpcEnvelope envelope)
    {
        if (!IsCorrelationId(envelope.CorrelationId))
        {
            return Error(IpcErrorCode.Malformed, "correlationId must be a GUID in D format.");
        }

        switch (envelope.MessageType)
        {
            case IpcMessageType.Request:
                if (string.IsNullOrWhiteSpace(envelope.Operation))
                {
                    return Error(IpcErrorCode.Malformed, "A request must name an operation.");
                }

                if (!IpcOperations.IsAllowed(envelope.Operation))
                {
                    return Error(IpcErrorCode.UnknownOperation, "Operation is not in the allowlist.");
                }

                if (envelope.Error is not null)
                {
                    return Error(IpcErrorCode.Malformed, "A request must not carry an error.");
                }

                return null;

            case IpcMessageType.Response:
                if (envelope.Error is not null && envelope.Payload is not null)
                {
                    return Error(IpcErrorCode.Malformed, "A response must carry a payload or an error, not both.");
                }

                if (envelope.Error is { } error)
                {
                    if (!Enum.IsDefined<IpcErrorCode>(error.Code))
                    {
                        return Error(IpcErrorCode.Malformed, "error.code is not a known failure code.");
                    }

                    if (string.IsNullOrWhiteSpace(error.Message))
                    {
                        return Error(IpcErrorCode.Malformed, "error.message must not be blank.");
                    }
                }

                return null;

            default:
                return Error(IpcErrorCode.Malformed, "messageType is not a known message type.");
        }
    }

    private static bool IsCorrelationId(string? value)
        => value is { Length: 36 } && Guid.TryParseExact(value, "D", out _);

    private static string? RecoverableCorrelationId(string? value)
        => IsCorrelationId(value) ? value : null;

    private static IpcError Error(IpcErrorCode code, string message)
        => new() { Code = code, Message = message };

    private static string PathSuffix(JsonException exception)
        => string.IsNullOrEmpty(exception.Path) ? string.Empty : " at " + exception.Path;

    private static string? ProbeCorrelationId(ReadOnlySpan<byte> body)
    {
        try
        {
            var probe = JsonSerializer.Deserialize<CorrelationProbe>(body, IpcJson.ProbeOptions);
            return IsCorrelationId(probe?.CorrelationId) ? probe!.CorrelationId : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private sealed record CorrelationProbe
    {
        public string? CorrelationId { get; init; }
    }
}
