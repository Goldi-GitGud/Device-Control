using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

/// <summary>F12: the recording sink is written from dispatcher threads and read by tests.</summary>
public sealed class RecordingNotificationSinkTests
{
    [Fact]
    public void ConcurrentWritesAreAllRecorded()
    {
        var sink = new RecordingNotificationSink();

        Parallel.For(0, 1000, index => sink.Show("Device Control", "message-" + index));

        Assert.Equal(1000, sink.Messages.Count);
        Assert.Contains("message-999", sink.AllText, StringComparison.Ordinal);
    }
}
