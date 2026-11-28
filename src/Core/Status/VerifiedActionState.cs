namespace DeviceControl.Core.Status;

/// <summary>
/// Verified operational state of a device family derived strictly from handler readback.
/// </summary>
public enum VerifiedActionState
{
    /// <summary>State has not been verified, could not be read back, or is ambiguous/partial.</summary>
    Unknown = 0,

    /// <summary>Target devices were verified off, muted, or disabled via post-action readback.</summary>
    Off = 1,

    /// <summary>Target devices were verified on, unmuted, or enabled via post-action readback.</summary>
    On = 2,
}
