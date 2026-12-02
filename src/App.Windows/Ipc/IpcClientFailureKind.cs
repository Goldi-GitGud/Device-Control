using DeviceControl.Core.Ipc;

namespace DeviceControl.App.Windows.Ipc;

public enum IpcClientFailureKind
{
    Unavailable = 1,

    Timeout = 2,

    Transport = 3,

    Protocol = 4,
}
