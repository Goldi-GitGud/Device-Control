using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;

namespace DeviceControl.Core.Ipc;

public sealed record IpcActionPayload
{
    public required string ActionId { get; init; }

    public required string Trigger { get; init; }

    public string? TargetDevice { get; init; }

    public bool PersistOnCleanExit { get; init; }

    public bool PersistOnReboot { get; init; }
}

public sealed record IpcActionItemPayload
{
    public required string ItemId { get; init; }

    public required ActionStatus Status { get; init; }

    public string? VerifiedState { get; init; }

    public string? Message { get; init; }

    public string? Detail { get; init; }
}

public sealed record IpcActionResultPayload
{
    public required ActionStatus Status { get; init; }

    public required string Mechanism { get; init; }

    public string? VerifiedState { get; init; }

    public string? Message { get; init; }

    public string? Detail { get; init; }

    public IReadOnlyList<IpcActionItemPayload> Items { get; init; } = [];
}

public static class IpcActionRules
{
    public const int MaxTriggerLength = 64;

    public const int MaxTargetDeviceLength = 512;

    public static bool IsExecutableActionId(string? actionId) =>
        ConfigActionCatalog.IsDeviceAction(actionId)
        || ConfigActionCatalog.IsVirtualCameraAction(actionId);

    public static bool IsValidTargetDevice(string? target)
    {
        if (target is null)
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(target)
            && target.Length <= MaxTargetDeviceLength
            && string.Equals(target, target.Trim(), StringComparison.Ordinal)
            && !target.Any(char.IsControl);
    }

    public static bool IsWellFormedTrigger(string? trigger)
    {
        if (string.IsNullOrEmpty(trigger) || trigger.Length > MaxTriggerLength)
        {
            return false;
        }

        var previousWasHyphen = true;
        foreach (var character in trigger)
        {
            if (character == '-')
            {
                if (previousWasHyphen)
                {
                    return false;
                }

                previousWasHyphen = true;
                continue;
            }

            var isLowerLetter = character is >= 'a' and <= 'z';
            if (previousWasHyphen)
            {
                if (!isLowerLetter)
                {
                    return false;
                }
            }
            else if (!isLowerLetter && character is not (>= '0' and <= '9'))
            {
                return false;
            }

            previousWasHyphen = false;
        }

        return !previousWasHyphen;
    }
}
