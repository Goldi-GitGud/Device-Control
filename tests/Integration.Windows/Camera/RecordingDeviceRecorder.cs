using DeviceControl.Service.Windows.State;

namespace DeviceControl.Integration.Windows.Camera;

internal sealed class RecordingDeviceRecorder : IDeviceChangeRecorder
{
    public List<DeviceChangeSet> Calls { get; } = [];

    public Func<DeviceChangeSet, DeviceRecordOutcome> Answer { get; set; } =
        _ => DeviceRecordOutcome.Stored();

    public ValueTask<DeviceRecordOutcome> RecordAsync(
        DeviceChangeSet changes,
        string caller,
        CancellationToken cancellationToken)
    {
        Calls.Add(changes);
        return ValueTask.FromResult(Answer(changes));
    }
}
