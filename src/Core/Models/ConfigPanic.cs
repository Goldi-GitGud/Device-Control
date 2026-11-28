namespace DeviceControl.Core.Models;

/// <summary>
/// Membership of the panic-all action. Each member names a device family whose
/// <c>.off</c> action is fired when <c>panic.all</c> runs.
/// </summary>
public sealed record ConfigPanic
{
    /// <summary>
    /// Default membership from the plan: microphone, camera, Bluetooth, WiFi, and Ethernet.
    /// </summary>
    public static IReadOnlyList<ConfigPanicCategory> DefaultIncludes { get; } = Array.AsReadOnly(
        new[]
        {
            ConfigPanicCategory.Mic,
            ConfigPanicCategory.Camera,
            ConfigPanicCategory.Bluetooth,
            ConfigPanicCategory.Wifi,
            ConfigPanicCategory.Ethernet,
        });

    /// <summary>Device families included in panic. Defaults to <see cref="DefaultIncludes"/>.</summary>
    public IReadOnlyList<ConfigPanicCategory> Includes { get; init; } = DefaultIncludes;
}
