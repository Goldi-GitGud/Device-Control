namespace DeviceControl.Core.State;

public sealed record DeviceChangeSet
{
    public IReadOnlyList<StateDeviceEntry> Disabled { get; init; } = [];

    public IReadOnlyList<string> Reenabled { get; init; } = [];

    public bool IsEmpty => Disabled.Count == 0 && Reenabled.Count == 0;
}

public sealed record DeviceRecordOutcome
{
    public required bool Recorded { get; init; }

    public string? Failure { get; init; }

    public static DeviceRecordOutcome Stored() => new() { Recorded = true };

    public static DeviceRecordOutcome Refused(string failure) =>
        new() { Recorded = false, Failure = failure };
}

public interface IDeviceChangeRecorder
{
    ValueTask<DeviceRecordOutcome> RecordAsync(
        DeviceChangeSet changes,
        string caller,
        CancellationToken cancellationToken);
}

public interface IDeviceRestorer
{
    string DeviceClass { get; }

    ValueTask<RestoreAttempt> RestoreAsync(
        StateDeviceEntry entry,
        CancellationToken cancellationToken);
}

public interface IMechanismRestorer
{
    string Mechanism { get; }

    ValueTask<RestoreAttempt> RestoreAsync(
        StateMechanismEntry entry,
        CancellationToken cancellationToken);
}

public sealed record StateSaveResult
{
    public required bool Succeeded { get; init; }

    public bool RemovedFile { get; init; }

    public string? Message { get; init; }

    public static StateSaveResult Ok(string? message = null, bool removedFile = false) =>
        new() { Succeeded = true, Message = message, RemovedFile = removedFile };

    public static StateSaveResult Failure(string message) =>
        new() { Succeeded = false, Message = message };
}

public sealed record StateUpdateResult
{
    public required StateLoadResult Loaded { get; init; }

    public StateSaveResult? Saved { get; init; }

    public bool IsRefused => Saved is null;
}

public static class StateSchema
{
    public const int Version = 2;

    public const int MinimumSupportedVersion = 1;

    public const string TemporaryExtension = ".tmp";

    public const string QuarantinePrefix = "state.corrupt-";
}
