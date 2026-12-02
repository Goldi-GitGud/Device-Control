namespace DeviceControl.Service.Windows.State;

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
