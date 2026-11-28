namespace DeviceControl.Core.Models;

/// <summary>
/// The kind of action a <see cref="ConfigAction"/> describes.
/// The value is serialized as a lowercase string (<c>device</c>, <c>launch</c>, <c>audio</c>, <c>panic</c>).
/// </summary>
public enum ConfigActionType
{
    Device,
    Launch,
    Audio,
    Panic,
}

/// <summary>Log verbosity configured for the application.</summary>
public enum ConfigLogLevel
{
    Trace,
    Debug,
    Info,
    Warn,
    Error,
    Off,
}

/// <summary>
/// Device families that can be members of the panic action.
/// These are semantic names; no OS device identity is encoded here.
/// </summary>
public enum ConfigPanicCategory
{
    Mic,
    Camera,
    Bluetooth,
    Wifi,
    Ethernet,
}

/// <summary>The device family addressed by a semantic device action id.</summary>
public enum ConfigDeviceKind
{
    Microphone,
    Camera,
    Bluetooth,
    Wifi,
    Ethernet,
}

/// <summary>The verb part of a semantic device action id.</summary>
public enum ConfigActionVerb
{
    Off,
    On,
    Toggle,
}
