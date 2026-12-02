namespace DeviceControl.Core.Ipc;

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
