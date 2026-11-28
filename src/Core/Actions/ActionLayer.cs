namespace DeviceControl.Core.Actions;

/// <summary>
/// Identifies the layer that produced an action outcome.
/// </summary>
/// <remarks>
/// L1 and L2 are not a mandatory sequence. An action selects exactly one mechanism;
/// the dispatcher only reports the layer of the mechanism that actually ran.
/// </remarks>
public enum ActionLayer
{
    /// <summary>
    /// OS or radio layer (L1): endpoint mute, radio off, privacy deny, firewall rule.
    /// </summary>
    L1OperatingSystem = 0,

    /// <summary>
    /// Device layer (L2): disable or enable a device node through the OS.
    /// </summary>
    L2Device = 1,

    /// <summary>
    /// User-session layer: shell launch and audio playback. Never routed through the service.
    /// </summary>
    UserSession = 2,
}
