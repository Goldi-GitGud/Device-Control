using System.Buffers.Binary;

namespace DeviceControl.Core.Ipc;

/// <summary>
/// Reads and writes length-prefixed frames over any <see cref="Stream"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Reading classifies an outcome three ways, and the difference is load-bearing.</b> A
/// complete frame leaves the stream in sync even when the frame broke a contract rule, so the
/// caller can answer with an error and keep the connection. A desynchronised stream cannot be
/// reused: the declared length was impossible, or the peer stopped mid-frame, so the position
/// of the next prefix is unknown. The caller must close it instead of reading on.
/// </para>
/// <para>
/// <b>The declared length is checked before the body is allocated.</b> An oversized length is
/// refused without a buffer, so a hostile prefix cannot turn into a large allocation.
/// </para>
/// <para>
/// <b>Transport faults are not protocol faults.</b> An <see cref="IOException"/> from the
/// underlying stream — a broken pipe, a reset — propagates, and the caller treats it as a
/// disconnect. Cancellation propagates the same way.
/// </para>
/// <para>
/// <b>Reads have no timeout of their own.</b> A peer that sends a prefix and then stalls is
/// indistinguishable from a slow one here, so the caller supplies a cancellation token with a
/// deadline.
/// </para>
/// </remarks>
public static class IpcStreamFraming
{
    /// <summary>Reads exactly one frame, or reports why it could not.</summary>
    /// <param name="stream">The connected stream. The caller owns its lifetime.</param>
    /// <param name="cancellationToken">Deadline for the frame, if the caller wants one.</param>
    /// <returns>A frame, a clean disconnect, or a fatal desynchronisation.</returns>
    /// <exception cref="IOException">The underlying stream failed in transport.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> fired.</exception>
    public static async ValueTask<IpcFrameReadResult> ReadAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var prefix = new byte[IpcProtocol.LengthPrefixBytes];
        var prefixRead = await stream
            .ReadAtLeastAsync(
                prefix,
                IpcProtocol.LengthPrefixBytes,
                throwOnEndOfStream: false,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (prefixRead == 0)
        {
            // Nothing arrived before the peer closed: an ordinary disconnect, not an error.
            return IpcFrameReadResult.Disconnected();
        }

        if (prefixRead < IpcProtocol.LengthPrefixBytes)
        {
            return IpcFrameReadResult.Desynchronised(
                Failure(
                    IpcErrorCode.Malformed,
                    "The peer closed the connection inside the length prefix."));
        }

        var declared = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (declared <= 0)
        {
            return IpcFrameReadResult.Desynchronised(
                Failure(
                    IpcErrorCode.Malformed,
                    "Frame declared a non-positive body length; the stream cannot be resynchronised."));
        }

        if (declared > IpcProtocol.MaxFrameBytes)
        {
            return IpcFrameReadResult.Desynchronised(
                Failure(
                    IpcErrorCode.Oversized,
                    "Frame declared " + declared + " bytes; the limit is " + IpcProtocol.MaxFrameBytes + "."));
        }

        var body = new byte[declared];
        try
        {
            await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException)
        {
            return IpcFrameReadResult.Desynchronised(
                Failure(
                    IpcErrorCode.Malformed,
                    "The peer closed the connection after " + declared + " bytes were declared."));
        }

        return IpcFrameReadResult.FromFrame(IpcCodec.DecodeBody(body));
    }

    /// <summary>Frames and writes one envelope, then flushes.</summary>
    /// <param name="stream">The connected stream. The caller owns its lifetime.</param>
    /// <param name="envelope">The envelope to send.</param>
    /// <param name="cancellationToken">Deadline for the write, if the caller wants one.</param>
    /// <exception cref="ArgumentNullException">A parameter is null.</exception>
    /// <exception cref="ArgumentException">
    /// The envelope breaks the contract or exceeds <see cref="IpcProtocol.MaxFrameBytes"/>.
    /// This is a defect in this build, not bad input, so it throws rather than reports.
    /// </exception>
    /// <exception cref="IOException">The underlying stream failed in transport.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> fired.</exception>
    public static async ValueTask WriteAsync(
        Stream stream,
        IpcEnvelope envelope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var frame = IpcCodec.Encode(envelope);
        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static IpcError Failure(IpcErrorCode code, string message) =>
        new() { Code = code, Message = message };
}
