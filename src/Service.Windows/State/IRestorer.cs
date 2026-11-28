namespace DeviceControl.Service.Windows.State;

/// <summary>
/// Puts back one device class at the OS level (L2): enable a node that was disabled.
/// </summary>
/// <remarks>
/// Restorers are registered per class, so a milestone that ships a mechanism also ships its
/// undo without touching the restore engine. A class with no restorer is reported as skipped
/// and its entries stay in the state file.
/// </remarks>
public interface IDeviceRestorer
{
    /// <summary>Device class key this restorer handles, for example <c>camera</c>.</summary>
    string DeviceClass { get; }

    /// <summary>
    /// Restores one device and reads the state back. Implementations must not throw for an
    /// ordinary failure: a device that cannot be found is
    /// <see cref="RestoreAttempt.Skipped"/> with <c>keepEntry: false</c>, and a failed write is
    /// <see cref="RestoreAttempt.Failed"/>.
    /// </summary>
    ValueTask<RestoreAttempt> RestoreAsync(
        StateDeviceEntry entry,
        CancellationToken cancellationToken);
}

/// <summary>
/// Puts back one mechanism state outside the device layer (L1): a radio, a mute, a rule.
/// </summary>
/// <remarks>
/// The same rules as <see cref="IDeviceRestorer"/> apply. A restorer for a mechanism that is
/// not implemented yet is registered on purpose (decision 3) and reports
/// <see cref="RestoreAttempt.Skipped"/>, so the record survives until the mechanism ships.
/// </remarks>
public interface IMechanismRestorer
{
    /// <summary>Mechanism key this restorer handles, for example <c>bluetooth</c>.</summary>
    string Mechanism { get; }

    /// <summary>Restores one mechanism entry and reads the state back.</summary>
    ValueTask<RestoreAttempt> RestoreAsync(
        StateMechanismEntry entry,
        CancellationToken cancellationToken);
}
