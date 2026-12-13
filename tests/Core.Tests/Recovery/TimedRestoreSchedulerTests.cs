using DeviceControl.Core.Recovery;
using DeviceControl.Core.Tests.Actions;
using Xunit;

namespace DeviceControl.Core.Tests.Recovery;

public sealed class TimedRestoreSchedulerTests
{
    [Fact]
    public void Schedule_FiresOnceWhenDurationElapses()
    {
        var time = new ManualTimeProvider();
        using var scheduler = new TimedRestoreScheduler(time);
        var fired = new List<TimedRestoreEntry>();
        scheduler.Expired += fired.Add;

        scheduler.Schedule("mic", "mic.on", "Mic", TimeSpan.FromMinutes(5));
        Assert.Single(scheduler.GetActive());

        time.Advance(TimeSpan.FromMinutes(4));
        Assert.Empty(fired);
        Assert.Single(scheduler.GetActive());

        time.Advance(TimeSpan.FromMinutes(1));
        var entry = Assert.Single(fired);
        Assert.Equal("mic", entry.Key);
        Assert.Equal("mic.on", entry.RestoreActionId);
        Assert.Equal("Mic", entry.Label);
        Assert.Empty(scheduler.GetActive());
    }

    [Fact]
    public void Schedule_ReplacesExistingTimerForSameKeyWithoutFiringStaleTimer()
    {
        var time = new ManualTimeProvider();
        using var scheduler = new TimedRestoreScheduler(time);
        var fired = new List<TimedRestoreEntry>();
        scheduler.Expired += fired.Add;

        scheduler.Schedule("camera", "camera.on", "Camera", TimeSpan.FromMinutes(5));
        time.Advance(TimeSpan.FromMinutes(3));
        scheduler.Schedule("camera", "camera.on", "Camera", TimeSpan.FromMinutes(10));

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty(fired);
        Assert.Single(scheduler.GetActive());

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Single(fired);
        Assert.Empty(scheduler.GetActive());
    }

    [Fact]
    public void CancelAndCancelAll_StopPendingRestores()
    {
        var time = new ManualTimeProvider();
        using var scheduler = new TimedRestoreScheduler(time);
        var fired = new List<TimedRestoreEntry>();
        scheduler.Expired += fired.Add;

        scheduler.Schedule("mic", "mic.on", "Mic", TimeSpan.FromMinutes(5));
        scheduler.Schedule("screen", "screen.off", "Curtain", TimeSpan.FromMinutes(15));

        Assert.True(scheduler.Cancel("mic"));
        Assert.False(scheduler.Cancel("mic"));
        Assert.Single(scheduler.GetActive());

        Assert.Equal(1, scheduler.CancelAll());
        Assert.Empty(scheduler.GetActive());

        time.Advance(TimeSpan.FromMinutes(30));
        Assert.Empty(fired);
    }

    [Fact]
    public void Schedule_RejectsNonPositiveDurationAndDisposedScheduler()
    {
        var time = new ManualTimeProvider();
        var scheduler = new TimedRestoreScheduler(time);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            scheduler.Schedule("mic", "mic.on", "Mic", TimeSpan.Zero));

        scheduler.Dispose();
        Assert.Throws<ObjectDisposedException>(() =>
            scheduler.Schedule("mic", "mic.on", "Mic", TimeSpan.FromMinutes(5)));
    }
}
