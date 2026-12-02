namespace DeviceControl.Service.Windows.State;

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
