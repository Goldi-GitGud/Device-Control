namespace DeviceControl.Core.Ipc;

public enum IpcErrorCode
{
    Malformed = 1,

    Oversized = 2,

    Unauthorized = 3,

    ProtocolMismatch = 4,

    UnknownOperation = 5,

    Timeout = 6,

    Internal = 7,

    Unavailable = 8,
}
