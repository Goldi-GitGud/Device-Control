namespace DeviceControl.Service.Windows.State;

/// <summary>
/// The devices one privileged action changed, in the shape the state file stores.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two directions, one write.</b> A device the service disabled needs a record; a device it
/// enabled must lose any record it had. Sending both in one call keeps the state file consistent
/// even when an action toggles several cameras at once.
/// </para>
/// <para>
/// <see cref="Disabled"/> entries always carry <see cref="StateDeviceEntry.PriorEnabled"/> true:
/// they describe a device that was usable before the service changed it.
/// </para>
/// </remarks>
public sealed record DeviceChangeSet
{
    /// <summary>Devices that are disabled now and must be enabled on restore.</summary>
    public IReadOnlyList<StateDeviceEntry> Disabled { get; init; } = [];

    /// <summary>Devices the service enabled, whose records must be removed.</summary>
    public IReadOnlyList<string> Reenabled { get; init; } = [];

    /// <summary>True when there is nothing to write.</summary>
    public bool IsEmpty => Disabled.Count == 0 && Reenabled.Count == 0;
}

/// <summary>Whether the state file now reflects a device change.</summary>
public sealed record DeviceRecordOutcome
{
    /// <summary>True when the change was stored (or cleared) successfully.</summary>
    public required bool Recorded { get; init; }

    /// <summary>Why the state file could not be updated, or null.</summary>
    public string? Failure { get; init; }

    /// <summary>The change is now in the state file.</summary>
    public static DeviceRecordOutcome Stored() => new() { Recorded = true };

    /// <summary>The change is not in the state file and must not be assumed recoverable.</summary>
    public static DeviceRecordOutcome Refused(string failure) =>
        new() { Recorded = false, Failure = failure };
}

/// <summary>
/// Records the devices a privileged action changed.
/// </summary>
/// <remarks>
/// The action handler owns the hardware and the readback; this seam owns the durable record.
/// A refusal is returned as a value, not thrown, because the handler must react to it (do not
/// perform a change that would have no record) rather than let an exception become a generic
/// service error.
/// </remarks>
public interface IDeviceChangeRecorder
{
    /// <summary>Stores disabled devices and clears records for re-enabled ones.</summary>
    /// <param name="changes">The devices changed by one action.</param>
    /// <param name="caller">Resolved pipe caller, for the audit log.</param>
    /// <param name="cancellationToken">Request budget.</param>
    ValueTask<DeviceRecordOutcome> RecordAsync(
        DeviceChangeSet changes,
        string caller,
        CancellationToken cancellationToken);
}
