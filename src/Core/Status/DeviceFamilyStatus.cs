using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Status;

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
