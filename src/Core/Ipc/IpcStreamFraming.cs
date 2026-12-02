using System.Buffers.Binary;

namespace DeviceControl.Core.Ipc;

public static class IpcStreamFraming
{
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
