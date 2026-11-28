namespace DeviceControl.Core.Ipc;

/// <summary>
/// The complete set of failure codes a response can carry.
/// </summary>
/// <remarks>
/// <para>
/// The set is closed and frozen at M2-2. A receiver that does not recognise a code treats the
/// message as malformed rather than mapping it to something plausible.
/// </para>
/// <para>
/// Codes are serialized as camelCase strings (<c>protocolMismatch</c>, <c>unknownOperation</c>).
/// </para>
/// </remarks>
public enum IpcErrorCode
{
    /// <summary>The frame was not valid JSON, was structurally wrong, or broke a contract rule.</summary>
    Malformed = 1,

    /// <summary>The declared body length exceeded <see cref="IpcProtocol.MaxFrameBytes"/>.</summary>
    Oversized = 2,

    /// <summary>The caller was not the interactive user who owns the pipe.</summary>
    Unauthorized = 3,

    /// <summary>The envelope carried a protocol version this build does not speak.</summary>
    ProtocolMismatch = 4,

    /// <summary>The operation is not in the allowlist.</summary>
    UnknownOperation = 5,

    /// <summary>The operation was allowed but did not finish within its budget.</summary>
    Timeout = 6,

    /// <summary>The service failed for a reason it could not classify more precisely.</summary>
    Internal = 7,

    /// <summary>The operation is reserved in the allowlist but not implemented in this build.</summary>
    Unavailable = 8,
}
