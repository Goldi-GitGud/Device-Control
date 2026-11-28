namespace DeviceControl.Core.Ipc;

/// <summary>
/// The outcome of one framed read: a frame, a clean disconnect, or a fatal desynchronisation.
/// </summary>
/// <remarks>
/// <para>
/// Exactly one of <see cref="Decoded"/>, a clean end of stream, or <see cref="Error"/> is
/// populated, and <see cref="Status"/> says which.
/// </para>
/// <para>
/// A <see cref="IpcFrameReadStatus.Frame"/> result may still describe an invalid frame: check
/// <see cref="IpcDecodeResult.IsSuccess"/>. That case keeps the stream usable, so the caller
/// answers with an error and continues. Only <see cref="IsFatal"/> requires closing.
/// </para>
/// </remarks>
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

    /// <summary>Which of the three outcomes this is.</summary>
    public IpcFrameReadStatus Status { get; }

    /// <summary>The decoded frame, or null when no complete frame was read.</summary>
    public IpcDecodeResult? Decoded { get; }

    /// <summary>The reason the stream is unusable, or null when it is not fatal.</summary>
    public IpcError? Error { get; }

    /// <summary>Best-effort correlation id, or null when none could be recovered.</summary>
    public string? CorrelationId { get; }

    /// <summary>True when a complete frame was read and the stream is still in sync.</summary>
    public bool IsFrame => Status == IpcFrameReadStatus.Frame;

    /// <summary>True when the peer disconnected cleanly between frames.</summary>
    public bool IsEndOfStream => Status == IpcFrameReadStatus.EndOfStream;

    /// <summary>True when the caller must close the stream instead of reading again.</summary>
    public bool IsFatal => Status == IpcFrameReadStatus.Fatal;

    /// <summary>Creates the result for a frame that was read in full.</summary>
    internal static IpcFrameReadResult FromFrame(IpcDecodeResult decoded) =>
        new(IpcFrameReadStatus.Frame, decoded, null, decoded.CorrelationId);

    /// <summary>Creates the result for a clean disconnect between frames.</summary>
    internal static IpcFrameReadResult Disconnected() =>
        new(IpcFrameReadStatus.EndOfStream, null, null, null);

    /// <summary>Creates the result for a stream that can no longer be trusted.</summary>
    internal static IpcFrameReadResult Desynchronised(IpcError error, string? correlationId = null) =>
        new(IpcFrameReadStatus.Fatal, null, error, correlationId);
}
