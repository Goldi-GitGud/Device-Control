namespace DeviceControl.Service.Windows.State;

public enum RestoreTriggerKind
{
    ManualForceAll = 0,

    CleanExit = 1,

    CrashOrReboot = 2,
}

public enum RestoreTarget
{
    Device = 0,

    Mechanism = 1,

    FirewallRule = 2,
}

public sealed record RestoreOutcome
{
    public required RestoreTarget Target { get; init; }

    public required string Key { get; init; }

    public string? InstanceId { get; init; }

    public required RestoreAttemptKind Kind { get; init; }

    public string? Detail { get; init; }

    public bool IsPersisted { get; init; }

    public bool IsResolved => Kind is RestoreAttemptKind.Restored or RestoreAttemptKind.AlreadyRestored;
}

public sealed record RestoreReport
{
    public IReadOnlyList<RestoreOutcome> Outcomes { get; init; } = [];

    public int RemainingDeviceCount { get; init; }

    public int RemainingMechanismCount { get; init; }

    public int RemainingFirewallRuleCount { get; init; }

    public int PersistedCount { get; init; }

    public IReadOnlyList<string> PersistedFamilies { get; init; } = [];

    public bool StateWritten { get; init; }

    public bool IsRefused { get; init; }

    public string? RefusalReason { get; init; }

    public int RestoredCount =>
        Outcomes.Count(outcome => outcome.Kind is RestoreAttemptKind.Restored or RestoreAttemptKind.AlreadyRestored);

    public int SkippedCount => Outcomes.Count(outcome => outcome.Kind == RestoreAttemptKind.Skipped);

    public int FailedCount => Outcomes.Count(outcome => outcome.Kind == RestoreAttemptKind.Failed);

    public int RemainingCount =>
        RemainingDeviceCount + RemainingMechanismCount + RemainingFirewallRuleCount;

    public int ActionableRemainingCount => Math.Max(0, RemainingCount - PersistedCount);

    public bool IsComplete => !IsRefused && RemainingCount == 0;

    public bool HasFailures => FailedCount > 0;

    public static RestoreReport Refused(string reason) =>
        new() { IsRefused = true, RefusalReason = reason, StateWritten = false };
}
