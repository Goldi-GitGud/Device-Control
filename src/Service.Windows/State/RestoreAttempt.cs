namespace DeviceControl.Service.Windows.State;

public enum RestoreAttemptKind
{
    Restored = 0,

    AlreadyRestored = 1,

    Skipped = 2,

    Failed = 3,
}

public sealed record RestoreAttempt
{
    public required RestoreAttemptKind Kind { get; init; }

    public string? Detail { get; init; }

    public bool KeepEntry { get; init; }

    public bool IsPersisted { get; init; }

    public bool IsResolved => Kind is RestoreAttemptKind.Restored or RestoreAttemptKind.AlreadyRestored;

    public static RestoreAttempt Restored(string? detail = null) =>
        new() { Kind = RestoreAttemptKind.Restored, Detail = detail };

    public static RestoreAttempt AlreadyRestored(string? detail = null) =>
        new() { Kind = RestoreAttemptKind.AlreadyRestored, Detail = detail };

    public static RestoreAttempt Skipped(string reason, bool keepEntry = true) =>
        new() { Kind = RestoreAttemptKind.Skipped, Detail = reason, KeepEntry = keepEntry };

    public static RestoreAttempt Persisted(string reason) =>
        new()
        {
            Kind = RestoreAttemptKind.Skipped,
            Detail = reason,
            KeepEntry = true,
            IsPersisted = true,
        };

    public static RestoreAttempt Failed(string reason) =>
        new() { Kind = RestoreAttemptKind.Failed, Detail = reason, KeepEntry = true };
}
