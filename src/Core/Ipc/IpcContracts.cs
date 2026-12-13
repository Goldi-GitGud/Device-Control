using System.Text.Json;
using DeviceControl.Core.Ipc;

namespace DeviceControl.Core.Ipc;

public sealed record IpcCallerIdentity
{
    public required uint ProcessId { get; init; }

    public required string Principal { get; init; }

    public string PrincipalLabel { get; init; } = "sid";

    public required bool IsInteractive { get; init; }

    public required uint? SessionId { get; init; }

    public string Describe() =>
        "pid=" + ProcessId
        + " " + PrincipalLabel + "=" + Principal
        + " session=" + (SessionId is { } session ? session.ToString() : "unknown")
        + " interactive=" + (IsInteractive ? "yes" : "no");
}

public enum IpcClientFailureKind
{
    Unavailable = 1,

    Timeout = 2,

    Transport = 3,

    Protocol = 4,
}

public sealed class IpcClientResult
{
    private IpcClientResult(IpcEnvelope? response, IpcClientFailureKind? failure, string? failureMessage)
    {
        Response = response;
        Failure = failure;
        FailureMessage = failureMessage;
    }

    public IpcEnvelope? Response { get; }

    public IpcClientFailureKind? Failure { get; }

    public string? FailureMessage { get; }

    public bool IsAnswered => Response is not null;

    public bool IsSuccess => Response is { Error: null };

    public IpcError? ServiceError => Response?.Error;

    internal static IpcClientResult Answered(IpcEnvelope response) =>
        new(response ?? throw new ArgumentNullException(nameof(response)), null, null);

    internal static IpcClientResult Failed(IpcClientFailureKind kind, string message) =>
        new(null, kind, message);
}

public sealed class IpcDecodeResult
{
    private IpcDecodeResult(IpcEnvelope? envelope, IpcError? error, string? correlationId)
    {
        Envelope = envelope;
        Error = error;
        CorrelationId = correlationId;
    }

    public IpcEnvelope? Envelope { get; }

    public IpcError? Error { get; }

    public string? CorrelationId { get; }

    public bool IsSuccess => Envelope is not null;

    internal static IpcDecodeResult Success(IpcEnvelope envelope) =>
        new(envelope, null, envelope.CorrelationId);

    internal static IpcDecodeResult Failure(IpcError error, string? correlationId = null) =>
        new(null, error, correlationId);

    internal static IpcDecodeResult Failure(IpcErrorCode code, string message, string? correlationId = null) =>
        new(null, new IpcError { Code = code, Message = message }, correlationId);
}

public sealed record IpcEnvelope
{
    public required int ProtocolVersion { get; init; }

    public required string CorrelationId { get; init; }

    public required IpcMessageType MessageType { get; init; }

    public string? Operation { get; init; }

    public JsonElement? Payload { get; init; }

    public IpcError? Error { get; init; }
}

public sealed record IpcError
{
    public required IpcErrorCode Code { get; init; }

    public required string Message { get; init; }

    public string? Detail { get; init; }
}

public enum IpcErrorCode
{
    Malformed = 1,

    Oversized = 2,

    Unauthorized = 3,

    ProtocolMismatch = 4,

    UnknownOperation = 5,

    Timeout = 6,

    Internal = 7,

    Unavailable = 8,
}

public sealed class IpcFrameReadResult
{
    private IpcFrameReadResult(
        IpcFrameReadStatus status,
        IpcDecodeResult? decoded,
        IpcError? error,
        string? correlationId)
    {
        Status = status;
        Decoded = decoded;
        Error = error;
        CorrelationId = correlationId;
    }

    public IpcFrameReadStatus Status { get; }

    public IpcDecodeResult? Decoded { get; }

    public IpcError? Error { get; }

    public string? CorrelationId { get; }

    public bool IsFrame => Status == IpcFrameReadStatus.Frame;

    public bool IsEndOfStream => Status == IpcFrameReadStatus.EndOfStream;

    public bool IsFatal => Status == IpcFrameReadStatus.Fatal;

    internal static IpcFrameReadResult FromFrame(IpcDecodeResult decoded) =>
        new(IpcFrameReadStatus.Frame, decoded, null, decoded.CorrelationId);

    internal static IpcFrameReadResult Disconnected() =>
        new(IpcFrameReadStatus.EndOfStream, null, null, null);

    internal static IpcFrameReadResult Desynchronised(IpcError error, string? correlationId = null) =>
        new(IpcFrameReadStatus.Fatal, null, error, correlationId);
}

public enum IpcFrameReadStatus
{
    Frame = 1,

    EndOfStream = 2,

    Fatal = 3,
}

public enum IpcMessageType
{
    Request = 1,

    Response = 2,
}

public static class IpcProtocol
{
    public const int Version = 4;

    public const int LengthPrefixBytes = 4;

    public const int MaxFrameBytes = 64 * 1024;

    public const int MaxJsonDepth = 32;

    public const string PipeName = "DeviceControl.v1";
}

public sealed record IpcStatusPayload
{
    public required int ServiceProcessId { get; init; }

    public required DateTimeOffset StartedAtUtc { get; init; }
}

public sealed class IpcStreamClientOptions
{
    public static IpcStreamClientOptions Default { get; } = new();

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan RestoreRequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan InitialReconnectDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    public TimeSpan MaxReconnectDelay { get; init; } = TimeSpan.FromSeconds(30);

    public double BackoffMultiplier { get; init; } = 2.0;

    public bool PersistConnection { get; init; } = true;

    public Func<string, string>? FormatProtocolMismatchMessage { get; init; }
}
