namespace DeviceControl.Core.Models;

public enum ConfigActionType
{
    Device,
    Launch,
    Audio,
    Panic,
}

public enum ConfigLogLevel
{
    Trace,
    Debug,
    Info,
    Warn,
    Error,
    Off,
}

public enum ConfigPanicCategory
{
    Mic,
    Camera,
    Bluetooth,
    Wifi,
    Ethernet,
}

public enum ConfigDeviceKind
{
    Microphone,
    Camera,
    Bluetooth,
    Wifi,
    Ethernet,
}

public enum ConfigActionVerb
{
    Off,
    On,
    Toggle,
}

public enum ConfigProfileTarget
{
    Mic,
    Camera,
    VirtualCamera,
    Bluetooth,
    Wifi,
    Ethernet,
    Screen,
    Obs,
}
