namespace DeviceControl.Core.Ipc;

/// <summary>
/// Outcome of decoding one frame. On failure <see cref="Envelope"/> is null and
/// <see cref="Error"/> explains why.
/// </summary>
/// <remarks>
/// <see cref="CorrelationId"/> is best effort: when the body was strict-parseable but broke a
/// rule (wrong version, unknown operation, error and payload together) it carries the id from
/// the envelope, and when the body was not parseable at all the decoder attempts a lenient
/// re-read of that single field. A responder should echo it when present so the caller can
/// fail fast instead of waiting for its timeout.
/// <para>
/// It is null when it could not be recovered, and it is never an unusable value: an id that is
/// not a GUID in <c>D</c> format is reported as null, because <see cref="IpcCodec.Encode"/>
/// would reject an error envelope that echoed it.
/// </para>
/// </remarks>
public sealed class IpcDecodeResult
{
    private IpcDecodeResult(IpcEnvelope? envelope, IpcError? error, string? correlationId)
    {
        Envelope = envelope;
        Error = error;
        CorrelationId = correlationId;
    }

    /// <summary>The decoded envelope, or null when decoding failed.</summary>
    public IpcEnvelope? Envelope { get; }

    /// <summary>The failure, or null on success.</summary>
    public IpcError? Error { get; }

    /// <summary>Best-effort correlation id, or null when it could not be recovered.</summary>
    public string? CorrelationId { get; }

    /// <summary>True when an envelope was produced.</summary>
    public bool IsSuccess => Envelope is not null;

    /// <summary>Creates a successful result.</summary>
    internal static IpcDecodeResult Success(IpcEnvelope envelope) =>
        new(envelope, null, envelope.CorrelationId);

    /// <summary>Creates a failed result.</summary>
    internal static IpcDecodeResult Failure(IpcError error, string? correlationId = null) =>
        new(null, error, correlationId);

    /// <summary>
    /// Creates a failed result whose code and message are fixed by the caller.
    /// </summary>
    internal static IpcDecodeResult Failure(IpcErrorCode code, string message, string? correlationId = null) =>
        new(null, new IpcError { Code = code, Message = message }, correlationId);
}
