namespace DeviceControl.Core.Ipc;

/// <summary>
/// Direction of an envelope on the wire.
/// </summary>
/// <remarks>
/// Serialized as the camelCase strings <c>request</c> and <c>response</c>. Integer values are
/// rejected on read so a numeric enum from a future version cannot be mistaken for a known
/// message type.
/// </remarks>
public enum IpcMessageType
{
    /// <summary>App to service: one operation and its optional payload.</summary>
    Request = 1,

    /// <summary>Service to app: the result or the error for one request.</summary>
    Response = 2,
}
