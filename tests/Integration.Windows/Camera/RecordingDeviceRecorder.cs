using DeviceControl.Service.Windows.State;

namespace DeviceControl.Integration.Windows.Camera;

/// <summary>Captures the device change sets the camera handler asks the service to store.</summary>
internal sealed class RecordingDeviceRecorder : IDeviceChangeRecorder
{
    /// <summary>Every change set, in order.</summary>
    public List<DeviceChangeSet> Calls { get; } = [];

    /// <summary>Answers the next record; the default stores it.</summary>
    public Func<DeviceChangeSet, DeviceRecordOutcome> Answer { get; set; } =
        _ => DeviceRecordOutcome.Stored();

    /// <inheritdoc />
    public ValueTask<DeviceRecordOutcome> RecordAsync(
        DeviceChangeSet changes,
        string caller,
        CancellationToken cancellationToken)
    {
        Calls.Add(changes);
        return ValueTask.FromResult(Answer(changes));
    }
}
