using DeviceControl.Core.Ipc;

namespace DeviceControl.Core.Ipc;

public enum IpcClientFailureKind
{
    Unavailable = 1,

    Timeout = 2,

    Transport = 3,

    Protocol = 4,
}
