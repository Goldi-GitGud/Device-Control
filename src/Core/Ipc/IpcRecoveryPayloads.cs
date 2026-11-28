namespace DeviceControl.Core.Ipc;

/// <summary>
/// Body of a <see cref="IpcOperations.Heartbeat"/> request.
/// </summary>
/// <remarks>
/// The instance id is informational: it names the app session that is alive, so the service
/// log can tell one session from the next. It is never a target and never decides what is
/// restored; a stale session's records are still restored (state schema rule 7).
/// </remarks>
public sealed record IpcHeartbeatPayload
{
    /// <summary>The app session that sent the heartbeat.</summary>
    public required Guid AppInstanceId { get; init; }
}

/// <summary>
/// Body of an <see cref="IpcOperations.Record"/> request: one mechanism the app changed.
/// </summary>
/// <remarks>
/// <para>
/// <b>Mechanism keys, not action mechanisms.</b> <see cref="Mechanism"/> is the state-file
/// registry key (<c>mic</c>, <c>bluetooth</c>, ...), not the handler label reported to the
/// tray (<c>endpoint-mute</c>). The service restores by registry key.
/// </para>
/// <para>
/// <b>Restore intent, not current state.</b> When <see cref="RestoreRequired"/> is true the
/// service records that this mechanism must be put back to <see cref="PriorState"/>; recovery
/// then applies that value. When it is false the app has already put the mechanism back, so
/// any existing record for the mechanism is removed and nothing is restored later. The boolean
/// exists because "restore to unmuted" and "there is nothing to restore" are different facts
/// that a prior-state string alone cannot express.
/// </para>
/// <para>
/// <b>Heartbeat first.</b> The state file names one owning app instance. A record is stamped with
/// the instance that the sender's most recent heartbeat named, so a client must heartbeat before
/// it records. A record that arrives first would inherit the id a crashed predecessor left in the
/// file, and the sender's own first heartbeat would then restore the change it had just recorded.
/// The tray reporter enforces this by sending a heartbeat before its first record.
/// </para>
/// <para>
/// The payload never carries a device instance id, a path, or an executable. Recording a
/// mechanism is not a way to point the privileged side at hardware of the caller's choosing.
/// </para>
/// </remarks>
public sealed record IpcRecordPayload
{
    /// <summary>Semantic action id for logs and notices, for example <c>mic.off</c>.</summary>
    public required string ActionId { get; init; }

    /// <summary>State-file mechanism key, for example <c>mic</c>.</summary>
    public required string Mechanism { get; init; }

    /// <summary>
    /// State to put back: <c>on</c>/<c>off</c> for radios and features, <c>muted</c>/<c>unmuted</c>
    /// for an endpoint. Ignored when <see cref="RestoreRequired"/> is false.
    /// </summary>
    public required string PriorState { get; init; }

    /// <summary>True when recovery must restore <see cref="PriorState"/>; false to forget it.</summary>
    public required bool RestoreRequired { get; init; }
}

/// <summary>
/// Body of a <see cref="IpcOperations.Heartbeat"/> or <see cref="IpcOperations.Record"/>
/// response: what is waiting to be restored.
/// </summary>
/// <remarks>
/// The count is what the service has recorded, not what the app thinks it changed. The app
/// uses it to show whether recovery is armed without reading the service's private state file.
/// </remarks>
public sealed record IpcRecoveryStatePayload
{
    /// <summary>True when at least one entry is recorded and recovery is armed.</summary>
    public required bool RestorePending { get; init; }

    /// <summary>Number of device, mechanism and firewall entries waiting to be restored.</summary>
    public required int PendingCount { get; init; }

    /// <summary>
    /// False when the service cannot use the state file at all (a newer schema or an
    /// unreadable file). The app must treat its changes as unrecorded, not as protected.
    /// </summary>
    public required bool StateUsable { get; init; }
}

/// <summary>
/// Body of an <see cref="IpcOperations.Restore"/> response: the honest outcome of one pass.
/// </summary>
/// <remarks>
/// A skipped entry is not a success: it is still recorded, and <see cref="Remaining"/> counts
/// it. <see cref="RefusalReason"/> is set when the state file must not be touched at all.
/// </remarks>
public sealed record IpcRestoreResultPayload
{
    /// <summary>Entries whose prior state is back (or was already in place).</summary>
    public required int Restored { get; init; }

    /// <summary>Entries this build could not act on; they stay recorded.</summary>
    public required int Skipped { get; init; }

    /// <summary>Entries a restorer tried and failed to restore; they stay recorded.</summary>
    public required int Failed { get; init; }

    /// <summary>Entries still in the state file after the pass.</summary>
    public required int Remaining { get; init; }

    /// <summary>True when the state file was written or deleted.</summary>
    public required bool StateWritten { get; init; }

    /// <summary>Why the pass was refused, or null when it ran.</summary>
    public string? RefusalReason { get; init; }
}
