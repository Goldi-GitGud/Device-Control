namespace DeviceControl.Core.Audio;

/// <summary>
/// One active capture endpoint that can be muted and read back.
/// </summary>
/// <remarks>
/// The handle is short-lived: an implementation enumerates endpoints for one action, the
/// caller applies and reads back, then disposes every handle. Keeping the interface narrow
/// makes both the app's mic handler and the service's mic restorer testable without touching
/// the machine's real microphone.
/// </remarks>
public interface ICaptureEndpoint : IDisposable
{
    /// <summary>The OS endpoint id (<c>IMMDevice::GetId</c>). Used in logs and item results.</summary>
    string Id { get; }

    /// <summary>
    /// Friendly display name read from Core Audio properties, or <see langword="null"/> when
    /// unavailable or not requested during enumeration.
    /// </summary>
    string? DisplayName => null;

    /// <summary>The endpoint's current mute state, read from the OS.</summary>
    bool IsMuted { get; }

    /// <summary>Sets the endpoint mute state. Throws when the OS rejects the change.</summary>
    void SetMuted(bool muted);
}

/// <summary>
/// Enumerates the currently active capture endpoints.
/// </summary>
/// <remarks>
/// "Active" is <c>DEVICE_STATE_ACTIVE</c>: present and enabled. It does not mean an application
/// is currently recording, because an endpoint mute silences both an existing stream and a
/// stream opened later.
/// </remarks>
public interface ICaptureEndpointSource
{
    /// <summary>
    /// Returns one handle per active capture endpoint. The caller owns and disposes them.
    /// Throws when Core Audio cannot enumerate the endpoints.
    /// </summary>
    IReadOnlyList<ICaptureEndpoint> GetActiveCaptureEndpoints();
}
