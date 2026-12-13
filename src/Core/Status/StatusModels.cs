using System.Collections.ObjectModel;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Status;

public sealed record ActionStatusSnapshot(
    IReadOnlyDictionary<ConfigDeviceKind, DeviceFamilyStatus> Families,
    ActionCompleted? LastCompletion = null,
    ActionCompleted? LastPanic = null)
{
    public static IReadOnlyList<ConfigDeviceKind> V1Families { get; } = Array.AsReadOnly(
        new[]
        {
            ConfigDeviceKind.Microphone,
            ConfigDeviceKind.Camera,
            ConfigDeviceKind.Bluetooth,
            ConfigDeviceKind.Wifi,
            ConfigDeviceKind.Ethernet,
        });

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

public sealed record DeviceFamilyStatus(
    ConfigDeviceKind Family,
    VerifiedActionState State = VerifiedActionState.Unknown,
    string? LastActionId = null,
    ActionStatus? LastStatus = null,
    string? Mechanism = null,
    string? VerifiedState = null,
    string? Message = null,
    string? Detail = null,
    TimeSpan? LastDuration = null,
    DateTimeOffset? UpdatedAt = null)
{
    public static DeviceFamilyStatus Unknown(ConfigDeviceKind family) => new(family);
}

public enum VerifiedActionState
{
    Unknown = 0,

    Off = 1,

    On = 2,
}
