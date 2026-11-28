using System.Buffers.Binary;
using System.Text;
using DeviceControl.Core.Ipc;

namespace DeviceControl.Core.Tests.Ipc;

/// <summary>
/// Builds raw frames for tests.
/// </summary>
/// <remarks>
/// Deliberately does not use <c>IpcCodec.Encode</c>: a decoding test must be able to present
/// bytes the encoder would never produce.
/// </remarks>
internal static class IpcTestFrames
{
    internal const string CorrelationId = "0f8fad5b-d9cb-469f-a165-70867728950e";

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

    internal static string Request(
        string operation = "status",
        string correlationId = CorrelationId,
        string? extraMembers = null) =>
        "{\"protocolVersion\":" + IpcProtocol.Version + ",\"correlationId\":\"" + correlationId
        + "\",\"messageType\":\"request\",\"operation\":\"" + operation + "\""
        + (extraMembers is null ? string.Empty : "," + extraMembers)
        + "}";

    internal static string Response(string body) =>
        "{\"protocolVersion\":" + IpcProtocol.Version + ",\"correlationId\":\"" + CorrelationId
        + "\",\"messageType\":\"response\"," + body + "}";
}
