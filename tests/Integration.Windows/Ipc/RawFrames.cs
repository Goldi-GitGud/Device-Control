using System.Buffers.Binary;
using System.Text;
using DeviceControl.Core.Ipc;

namespace DeviceControl.Integration.Windows.Ipc;

/// <summary>
/// Builds raw frames for the pipe tests, so a client can send bytes the encoder would never
/// produce.
/// </summary>
internal static class RawFrames
{
    internal static byte[] Frame(string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var frame = new byte[IpcProtocol.LengthPrefixBytes + bytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, bytes.Length);
        bytes.CopyTo(frame.AsSpan(IpcProtocol.LengthPrefixBytes));
        return frame;
    }

    internal static byte[] PrefixOnly(int declaredLength)
    {
        var frame = new byte[IpcProtocol.LengthPrefixBytes];
        BinaryPrimitives.WriteInt32LittleEndian(frame, declaredLength);
        return frame;
    }
}
