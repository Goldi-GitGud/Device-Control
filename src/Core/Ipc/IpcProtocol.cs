namespace DeviceControl.Core.Ipc;

/// <summary>
/// Frozen constants for the named-pipe protocol between the app and the service.
/// </summary>
/// <remarks>
/// <para>
/// A frame is a 4-byte little-endian signed body length followed by that many UTF-8 JSON
/// bytes. The length is the only framing; there is no delimiter and no compression.
/// </para>
/// <para>
/// The contract was fixed at M2-2 and extended twice: at M2-5, when
/// <see cref="IpcOperations.Record"/> joined the allowlist (owner decision 11), and at M3-0,
/// when <see cref="IpcOperations.Action"/> did (owner decision 14). Any change to a field name,
/// an operation name, an error code, or the framing bumps <see cref="Version"/>; a receiver
/// rejects a different version with <see cref="IpcErrorCode.ProtocolMismatch"/> instead of
/// guessing. A payload shape may gain a field without a bump only when the field has a default
/// the reader can honour.
/// </para>
/// <para>
/// The size cap is enforced before the body is read, so a hostile or corrupt length cannot
/// make either side allocate an unbounded buffer.
/// </para>
/// </remarks>
public static class IpcProtocol
{
    /// <summary>The protocol version carried by every envelope.</summary>
    /// <remarks>
    /// 1: M2-2 baseline. 2: <c>record</c> added (decision 12). 3: <c>action</c> added
    /// (decision 15).
    /// </remarks>
    public const int Version = 3;

    /// <summary>Number of bytes in the little-endian body length prefix.</summary>
    public const int LengthPrefixBytes = 4;

    /// <summary>Largest permitted JSON body, in bytes.</summary>
    public const int MaxFrameBytes = 64 * 1024;

    /// <summary>Largest permitted JSON nesting depth.</summary>
    public const int MaxJsonDepth = 32;

    /// <summary>Pipe name, without the <c>\\.\pipe\</c> prefix.</summary>
    public const string PipeName = "DeviceControl.v1";
}
