using DeviceControl.Core.Actions;

namespace DeviceControl.Service.Windows.Actions;

/// <summary>
/// One <c>action</c> request that already passed the IPC contract checks.
/// </summary>
/// <remarks>
/// The command carries only what the wire contract allowed: a built-in action id, an opaque
/// trigger label, and the resolved pipe caller for the audit log. It never carries a device
/// instance id, so the executor resolves its own targets from the OS.
/// </remarks>
public sealed record ActionCommand
{
    /// <summary>Built-in device action id, for example <c>camera.off</c>.</summary>
    public required string ActionId { get; init; }

    /// <summary>Trigger label for the log, for example <c>hotkey</c>.</summary>
    public required string Trigger { get; init; }

    /// <summary>Resolved pipe caller, in the form the service log uses for audit lines.</summary>
    public required string Caller { get; init; }
}

/// <summary>
/// What one privileged action actually did.
/// </summary>
/// <remarks>
/// <see cref="Mechanism"/> is the stable label shown to the tray and written to the log, for
/// example <c>device-disable</c>. It names the mechanism that ran, not the action id.
/// </remarks>
public sealed record ActionCommandOutcome
{
    /// <summary>Stable label of the mechanism that ran.</summary>
    public required string Mechanism { get; init; }

    /// <summary>Outcome, including the state read back from the target.</summary>
    public required ActionHandlerResult Result { get; init; }
}
