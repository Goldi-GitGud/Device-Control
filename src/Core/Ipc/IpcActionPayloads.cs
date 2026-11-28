using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;

namespace DeviceControl.Core.Ipc;

/// <summary>
/// Body of an <see cref="IpcOperations.Action"/> request: one semantic action the app asks the
/// privileged side to run.
/// </summary>
/// <remarks>
/// <para>
/// <b>An id, never a target.</b> <see cref="ActionId"/> is a built-in device action id from
/// <see cref="ConfigActionCatalog"/> (<c>camera.off</c>, <c>wifi.toggle</c>, ...). The service
/// decides which devices that id applies to; nothing in this payload can point it at hardware
/// the caller chose. That is the same rule <see cref="IpcOperations.Record"/> and
/// <see cref="IpcOperations.Restore"/> follow, and it is why the M0-10 spike's
/// instance-id-bearing <c>device.cycle</c> was not shipped.
/// </para>
/// <para>
/// <see cref="Trigger"/> is an opaque label such as <c>hotkey</c>, <c>tray</c> or <c>panic</c>.
/// It is only written to the service log, so it is held to the same token shape as a state key
/// rather than accepting free text.
/// </para>
/// <para>
/// The service records what it changed itself; the app must not also send <c>record</c> for the
/// same change, or two owners would try to undo it.
/// </para>
/// </remarks>
public sealed record IpcActionPayload
{
    /// <summary>Built-in device action id, for example <c>camera.off</c>.</summary>
    public required string ActionId { get; init; }

    /// <summary>Trigger label for the log, for example <c>hotkey</c>.</summary>
    public required string Trigger { get; init; }
}

/// <summary>
/// One item in an <see cref="IpcActionResultPayload"/>.
/// </summary>
/// <remarks>
/// <see cref="PriorState"/> is deliberately not on the wire. The service owns the restore
/// record for anything it changed; handing the app a prior state would invite a second,
/// competing record for the same device.
/// </remarks>
public sealed record IpcActionItemPayload
{
    /// <summary>Stable item id, for example a device instance id, for logs and diagnosis.</summary>
    public required string ItemId { get; init; }

    /// <summary>Outcome for this item.</summary>
    public required ActionStatus Status { get; init; }

    /// <summary>State read back for this item, or null when no readback was possible.</summary>
    public string? VerifiedState { get; init; }

    /// <summary>Human-readable summary for this item.</summary>
    public string? Message { get; init; }

    /// <summary>Optional diagnostic detail for this item.</summary>
    public string? Detail { get; init; }
}

/// <summary>
/// Body of an <see cref="IpcOperations.Action"/> response: what the service actually did.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Status"/> and <see cref="VerifiedState"/> come from reading the target back after
/// the change, never from the request or from a process exit code. A caller that receives
/// <see cref="ActionStatus.Failed"/> must not treat the change as applied; a
/// <see cref="ActionStatus.Partial"/> outcome carries the per-item answers in
/// <see cref="Items"/>.
/// </para>
/// <para>
/// The app maps this onto its own <see cref="DeviceControl.Core.Actions.ActionResult"/> and adds
/// the fields the service does not know: layer, device key, and measured duration.
/// </para>
/// </remarks>
public sealed record IpcActionResultPayload
{
    /// <summary>Overall outcome of the action.</summary>
    public required ActionStatus Status { get; init; }

    /// <summary>Stable label of the mechanism the service used, for example <c>device-disable</c>.</summary>
    public required string Mechanism { get; init; }

    /// <summary>State read back after the change, or null when no readback was possible.</summary>
    public string? VerifiedState { get; init; }

    /// <summary>Human-readable summary suitable for a log line or tray notification.</summary>
    public string? Message { get; init; }

    /// <summary>Optional diagnostic detail.</summary>
    public string? Detail { get; init; }

    /// <summary>Per-item outcomes, populated for multi-target actions.</summary>
    public IReadOnlyList<IpcActionItemPayload> Items { get; init; } = [];
}

/// <summary>
/// Structural rules for an <see cref="IpcActionPayload"/> that the strict JSON reader cannot
/// express.
/// </summary>
/// <remarks>
/// The reader rejects an unknown, duplicated, or missing member. It cannot know whether an id is
/// a real action or whether a trigger is safe to log, so the router checks that here and answers
/// <see cref="IpcErrorCode.Malformed"/> for a payload that is structurally valid but semantically
/// outside the contract.
/// </remarks>
public static class IpcActionRules
{
    /// <summary>Longest trigger label accepted, matching the state-file key limit.</summary>
    public const int MaxTriggerLength = 64;

    /// <summary>True when <paramref name="actionId"/> is a built-in device action id.</summary>
    /// <remarks>
    /// <c>panic.all</c> is not a device action: panic is orchestrated in the app and fans out to
    /// the individual ids. A user-defined action id never reaches the service either.
    /// </remarks>
    public static bool IsExecutableActionId(string? actionId) =>
        ConfigActionCatalog.IsDeviceAction(actionId);

    /// <summary>
    /// True when <paramref name="trigger"/> is a lowercase token such as <c>hotkey</c> or
    /// <c>tray</c>.
    /// </summary>
    /// <remarks>
    /// Same shape as a state-file key: a letter, then letters, digits and single hyphens. The
    /// trigger is written to the service log, so free text is refused rather than quoted into an
    /// audit line.
    /// </remarks>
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
