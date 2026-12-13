using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Startup;

public sealed class AppProfileWatcherTests
{
    [Fact]
    public void EmptyRules_KeepsPollingStoppedZeroIdleOverhead()
    {
        using var watcher = new AppProfileWatcher(
            (id, _) => Task.FromResult(Ok(id)),
            () => new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            TimeSpan.FromSeconds(5));

        Assert.False(watcher.IsPollingActive);

        watcher.UpdateRules(new[]
        {
            new ConfigAutoProfileRule { Process = "zoom.exe", Profile = "profile.meeting" },
        });
        Assert.True(watcher.IsPollingActive);

        watcher.UpdateRules(Array.Empty<ConfigAutoProfileRule>());
        Assert.False(watcher.IsPollingActive);
    }

    [Fact]
    public async Task PollOnce_TriggersProfileOnStartWithoutRepeat_AndRestoresOnExit()
    {
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var triggered = new List<string>();

        using var watcher = new AppProfileWatcher(
            (id, _) =>
            {
                triggered.Add(id);
                return Task.FromResult(Ok(id));
            },
            () => new HashSet<string>(running, StringComparer.OrdinalIgnoreCase),
            TimeSpan.FromHours(1));

        watcher.UpdateRules(new[]
        {
            new ConfigAutoProfileRule { Process = "zoom.exe", Profile = "profile.meeting", RestoreOnExit = true },
            new ConfigAutoProfileRule { Process = "obs64.exe", Profile = "profile.stream", RestoreOnExit = false },
        });

        await watcher.PollOnceAsync();
        Assert.Empty(triggered);

        running.Add("zoom");
        await watcher.PollOnceAsync();
        await watcher.PollOnceAsync();
        Assert.Equal(new[] { "profile.meeting" }, triggered);

        running.Remove("zoom");
        await watcher.PollOnceAsync();
        Assert.Equal(new[] { "profile.meeting", ConfigActionCatalog.PanicRestore }, triggered);

        // RestoreOnExit == false must not fire panic.restore on process exit.
        running.Add("obs64");
        await watcher.PollOnceAsync();
        running.Remove("obs64");
        await watcher.PollOnceAsync();
        Assert.Equal(new[] { "profile.meeting", ConfigActionCatalog.PanicRestore, "profile.stream" }, triggered);
    }

    private static ActionResult Ok(string id) =>
        new()
        {
            ActionId = id,
            DeviceKey = id,
            Layer = ActionLayer.UserSession,
            Status = ActionStatus.Ok,
            Mechanism = "test",
            Duration = TimeSpan.Zero,
        };
}
