namespace DeviceControl.Service.Windows.State;

/// <summary>The kind of record an outcome belongs to.</summary>
public enum RestoreTarget
{
    /// <summary>An L2 device enable/disable.</summary>
    Device = 0,

    /// <summary>An L1 mechanism state such as a radio or a mute.</summary>
    Mechanism = 1,

    /// <summary>A firewall rule created by the app (reserved).</summary>
    FirewallRule = 2,
}

/// <summary>What happened to one state entry during a restore.</summary>
public sealed record RestoreOutcome
{
    /// <summary>Which collection the entry came from.</summary>
    public required RestoreTarget Target { get; init; }

    /// <summary>Device class, mechanism key, or rule name.</summary>
    public required string Key { get; init; }

    /// <summary>Device instance id, for <see cref="RestoreTarget.Device"/> entries.</summary>
    public string? InstanceId { get; init; }

    /// <summary>How the attempt ended.</summary>
    public required RestoreAttemptKind Kind { get; init; }

    /// <summary>Readback value or skip reason, or null.</summary>
    public string? Detail { get; init; }

    /// <summary>True when the prior state is back or was never changed.</summary>
    public bool IsResolved => Kind is RestoreAttemptKind.Restored or RestoreAttemptKind.AlreadyRestored;
}

/// <summary>
/// The result of one pass over the state file, including what is still recorded afterwards.
/// </summary>
/// <remarks>
/// The report is the honest view the caller may show: a skipped entry is not a success, and
/// <see cref="IsComplete"/> is true only when nothing remains to restore.
/// </remarks>
public sealed record RestoreReport
{
    /// <summary>One entry per device, mechanism and firewall rule that was considered.</summary>
    public IReadOnlyList<RestoreOutcome> Outcomes { get; init; } = [];

    /// <summary>Device entries still in the state file after this pass.</summary>
    public int RemainingDeviceCount { get; init; }

    /// <summary>Mechanism entries still in the state file after this pass.</summary>
    public int RemainingMechanismCount { get; init; }

    /// <summary>Firewall rule entries still in the state file after this pass.</summary>
    public int RemainingFirewallRuleCount { get; init; }

    /// <summary>True when the store successfully wrote (or deleted) the state file.</summary>
    public bool StateWritten { get; init; }

    /// <summary>True when nothing was attempted because the state file must not be touched.</summary>
    public bool IsRefused { get; init; }

    /// <summary>Why the pass was refused, or null.</summary>
    public string? RefusalReason { get; init; }

    /// <summary>Number of entries whose prior state is back.</summary>
    public int RestoredCount =>
        Outcomes.Count(outcome => outcome.Kind is RestoreAttemptKind.Restored or RestoreAttemptKind.AlreadyRestored);

    /// <summary>Number of entries this build could not act on.</summary>
    public int SkippedCount => Outcomes.Count(outcome => outcome.Kind == RestoreAttemptKind.Skipped);

    /// <summary>Number of entries a restorer tried and failed to restore.</summary>
    public int FailedCount => Outcomes.Count(outcome => outcome.Kind == RestoreAttemptKind.Failed);

    /// <summary>Entries still recorded for a later attempt.</summary>
    public int RemainingCount =>
        RemainingDeviceCount + RemainingMechanismCount + RemainingFirewallRuleCount;

    /// <summary>True when nothing is left to restore.</summary>
    public bool IsComplete => !IsRefused && RemainingCount == 0;

    /// <summary>True when at least one restorer reported a failure.</summary>
    public bool HasFailures => FailedCount > 0;

    /// <summary>A pass that did not run because the state file must not be replaced.</summary>
    public static RestoreReport Refused(string reason) =>
        new() { IsRefused = true, RefusalReason = reason, StateWritten = false };
}
