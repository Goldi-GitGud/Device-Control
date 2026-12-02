namespace DeviceControl.Core.Ipc;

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
