using System.Collections.ObjectModel;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Status;

/// <summary>
/// Immutable point-in-time snapshot of verified status across all five v1 device families.
/// </summary>
public sealed record ActionStatusSnapshot(
    IReadOnlyDictionary<ConfigDeviceKind, DeviceFamilyStatus> Families,
    ActionCompleted? LastCompletion = null,
    ActionCompleted? LastPanic = null)
{
    /// <summary>All five v1 device families in canonical display order.</summary>
    public static IReadOnlyList<ConfigDeviceKind> V1Families { get; } = Array.AsReadOnly(
        new[]
        {
            ConfigDeviceKind.Microphone,
            ConfigDeviceKind.Camera,
            ConfigDeviceKind.Bluetooth,
            ConfigDeviceKind.Wifi,
            ConfigDeviceKind.Ethernet,
        });

    /// <summary>Initial snapshot with every v1 family set to <see cref="VerifiedActionState.Unknown"/>.</summary>
    public static ActionStatusSnapshot Empty { get; } = new(CreateInitialFamilies());

    internal static IReadOnlyDictionary<ConfigDeviceKind, DeviceFamilyStatus> CreateInitialFamilies()
    {
        var initial = new Dictionary<ConfigDeviceKind, DeviceFamilyStatus>(V1Families.Count);
        foreach (var family in V1Families)
        {
            initial[family] = DeviceFamilyStatus.Unknown(family);
        }

        return new ReadOnlyDictionary<ConfigDeviceKind, DeviceFamilyStatus>(initial);
    }
}
