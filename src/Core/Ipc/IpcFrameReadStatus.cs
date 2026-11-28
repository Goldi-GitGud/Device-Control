namespace DeviceControl.Core.Ipc;

/// <summary>
/// Outcome category of one <see cref="IpcStreamFraming.ReadAsync"/> call.
/// </summary>
/// <remarks>
/// The difference between <see cref="EndOfStream"/> and <see cref="Fatal"/> is load-bearing.
/// A clean end of stream is an ordinary disconnect and ends the conversation quietly. A
/// desynchronised stream must be closed rather than read again, because the position of the
/// next length prefix is no longer known.
/// </remarks>
public enum IpcFrameReadStatus
{
    /// <summary>A complete frame was read and the stream is still in sync.</summary>
    Frame = 1,

    /// <summary>The peer closed the connection before starting a frame.</summary>
    EndOfStream = 2,

    /// <summary>The stream cannot be resynchronised; the caller must close it.</summary>
    Fatal = 3,
}
