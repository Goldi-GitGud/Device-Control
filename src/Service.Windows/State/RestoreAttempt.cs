namespace DeviceControl.Service.Windows.State;

/// <summary>How one restore attempt ended.</summary>
public enum RestoreAttemptKind
{
    /// <summary>The prior state was put back and read back.</summary>
    Restored = 0,

    /// <summary>The prior state was already the current state; nothing was changed.</summary>
    AlreadyRestored = 1,

    /// <summary>
    /// No restorer, an unsupported mechanism, or a target that no longer exists. Never
    /// reported as success.
    /// </summary>
    Skipped = 2,

    /// <summary>A restorer ran and the readback did not match the prior state.</summary>
    Failed = 3,
}

/// <summary>The result one restorer reports for one entry.</summary>
/// <remarks>
/// <see cref="KeepEntry"/> decides whether the entry survives in the state file. An entry is
/// removed only when its prior state is genuinely back, or when the target is gone for good.
/// Anything this build cannot act on stays put, so a later build or the next attempt can still
/// see it.
/// </remarks>
public sealed record RestoreAttempt
{
    /// <summary>How the attempt ended.</summary>
    public required RestoreAttemptKind Kind { get; init; }

    /// <summary>Operator-facing explanation: the readback value, or why it was skipped.</summary>
    public string? Detail { get; init; }

    /// <summary>
    /// True to leave the entry in the state file. Meaningful for
    /// <see cref="RestoreAttemptKind.Skipped"/>; a failed attempt is always kept and a
    /// successful one is always removed.
    /// </summary>
    public bool KeepEntry { get; init; }

    /// <summary>True when the prior state is back, so the entry can be removed.</summary>
    public bool IsResolved => Kind is RestoreAttemptKind.Restored or RestoreAttemptKind.AlreadyRestored;

    /// <summary>The prior state was restored and verified.</summary>
    public static RestoreAttempt Restored(string? detail = null) =>
        new() { Kind = RestoreAttemptKind.Restored, Detail = detail };

    /// <summary>Nothing had to change; the prior state was already in place.</summary>
    public static RestoreAttempt AlreadyRestored(string? detail = null) =>
        new() { Kind = RestoreAttemptKind.AlreadyRestored, Detail = detail };

    /// <summary>
    /// The attempt did not happen. <paramref name="keepEntry"/> defaults to true because
    /// dropping a record the caller could not handle is the dangerous default.
    /// </summary>
    public static RestoreAttempt Skipped(string reason, bool keepEntry = true) =>
        new() { Kind = RestoreAttemptKind.Skipped, Detail = reason, KeepEntry = keepEntry };

    /// <summary>The attempt ran and did not produce the prior state. The entry is kept.</summary>
    public static RestoreAttempt Failed(string reason) =>
        new() { Kind = RestoreAttemptKind.Failed, Detail = reason, KeepEntry = true };
}
