using System.Collections.Concurrent;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using DeviceControl.Integration.Windows.Tray;
using Xunit;

namespace DeviceControl.Integration.Windows.Stress;

[Collection(StressCollection.Name)]
public sealed class RepeatGuardStressTests
{
    private const int BurstCount = 25;

    [Fact]
    public async Task DirectDispatcher_BurstWithinRepeatGuardWindow_ExecutesOnceAndSuppresses24Cleanly()
    {
        var clock = new StressManualTimeProvider();
        using var dispatcher = new ActionDispatcher(
            new ActionDispatcherOptions
            {
                RepeatGuardWindow = TimeSpan.FromMilliseconds(300),
            },
            clock);

        var tracker = new ActionStatusTracker();
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);
        var completions = new ConcurrentQueue<ActionCompleted>();
        var statusChanges = 0;

        tracker.Changed += _ => Interlocked.Increment(ref statusChanges);
        using var trackerSub = dispatcher.Subscribe(tracker);
        using var presenterSub = dispatcher.Subscribe(presenter);
        dispatcher.Completed += completions.Enqueue;

        var executionCount = 0;
        var handler = new StressDelegateActionHandler("endpoint-mute", async (_, ct) =>
        {
            Interlocked.Increment(ref executionCount);
            await Task.Delay(10, ct).ConfigureAwait(false);
            return ActionHandlerResult.Ok("muted");
        });

        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, BurstCount)
            .Select(_ => Task.Run(async () =>
            {
                await startGate.Task.ConfigureAwait(false);
                return await dispatcher.EnqueueAsync(new ActionRequest
                {
                    ActionId = "mic.toggle",
                    DeviceKey = "mic",
                    Layer = ActionLayer.L2Device,
                    Trigger = AppHost.HotkeyTrigger,
                    Handler = handler,
                }).ConfigureAwait(false);
            }))
            .ToArray();

        startGate.TrySetResult();
        var results = await Task.WhenAll(tasks).WaitAsync(StressTestSupport.WaitTimeout);

        Assert.Equal(1, Volatile.Read(ref executionCount));
        Assert.Equal(1, results.Count(r => r.Status == ActionStatus.Ok && r.Failure is null));
        Assert.Equal(
            BurstCount - 1,
            results.Count(r => r.Status == ActionStatus.Failed && r.Failure == ActionFailureKind.SuppressedByRepeatGuard));

        Assert.Equal(BurstCount, completions.Count);
        Assert.Equal(1, Volatile.Read(ref statusChanges));
        Assert.Equal(VerifiedActionState.Off, tracker.GetFamily(ConfigDeviceKind.Microphone).State);
        Assert.Equal("muted", tracker.GetFamily(ConfigDeviceKind.Microphone).VerifiedState);

        var notification = Assert.Single(sink.Messages);
        Assert.Equal("Device Control - mic.toggle", notification.Title);
    }

    [Fact]
    public async Task AppHostHotkeys_BurstWithinRepeatGuardWindow_ExecutesOnceAndIgnoresAll24Suppressions()
    {
        using var dir = new TempStressDirectory("repeat-host-burst");
        var configPath = dir.PathFor("config.json");
        File.WriteAllText(
            configPath,
            StressTestSupport.BuildConfigJson(
                includes: ["mic"],
                triggers: [("Ctrl+Alt+M", "mic.toggle")]));

        var clock = new StressManualTimeProvider();
        var hotkeys = new FakeHotkeyProvider();
        var sink = new RecordingNotificationSink();
        using var dispatcher = new ActionDispatcher(
            new ActionDispatcherOptions
            {
                RepeatGuardWindow = TimeSpan.FromMilliseconds(300),
            },
            clock);
        using var host = new AppHost(
            configPath,
            hotkeys,
            dispatcher,
            sink,
            logDirectory: dir.PathFor("logs"));

        var executionCount = 0;
        var muted = false;
        host.RegisterHandlers(registry =>
        {
            registry.Register("mic.toggle", new StressDelegateActionHandler("endpoint-mute", async (_, ct) =>
            {
                Interlocked.Increment(ref executionCount);
                await Task.Delay(5, ct).ConfigureAwait(false);
                muted = !muted;
                return ActionHandlerResult.Ok(muted ? "muted" : "unmuted");
            }));
        });

        Assert.True(host.Start().Success);

        var completions = new ConcurrentQueue<ActionCompleted>();
        var statusChanges = 0;
        dispatcher.Completed += completions.Enqueue;
        host.StatusTracker.Changed += _ => Interlocked.Increment(ref statusChanges);

        var combo = HotkeyParser.Parse("Ctrl+Alt+M");
        for (var i = 0; i < BurstCount; i++)
        {
            hotkeys.Raise(combo, "mic.toggle");
        }

        await StressTestSupport.WaitUntilAsync(
            () => completions.Count == BurstCount,
            "all 25 burst completions via AppHost");

        Assert.Equal(1, Volatile.Read(ref executionCount));
        Assert.Single(completions, c => c.Result.Status == ActionStatus.Ok && c.Result.Failure is null);
        Assert.Equal(
            BurstCount - 1,
            completions.Count(c => c.Result.Failure == ActionFailureKind.SuppressedByRepeatGuard));

        Assert.Equal(1, Volatile.Read(ref statusChanges));
        Assert.Equal(VerifiedActionState.Off, host.StatusTracker.GetFamily(ConfigDeviceKind.Microphone).State);
        Assert.Equal("muted", host.StatusTracker.GetFamily(ConfigDeviceKind.Microphone).VerifiedState);

        var notification = Assert.Single(sink.Messages);
        Assert.Equal("Device Control - mic.toggle", notification.Title);

        host.Shutdown();
    }

    [Fact]
    public async Task BackToBackTogglesSpacedPastRepeatGuardWindow_ExecuteSequentiallyAndToggleStateCleanly()
    {
        using var dir = new TempStressDirectory("repeat-spaced");
        var configPath = dir.PathFor("config.json");
        File.WriteAllText(
            configPath,
            StressTestSupport.BuildConfigJson(
                includes: ["mic"],
                triggers: [("Ctrl+Alt+M", "mic.toggle")]));

        var clock = new StressManualTimeProvider();
        var window = TimeSpan.FromMilliseconds(300);
        var hotkeys = new FakeHotkeyProvider();
        var sink = new RecordingNotificationSink();
        using var dispatcher = new ActionDispatcher(
            new ActionDispatcherOptions
            {
                RepeatGuardWindow = window,
            },
            clock);
        using var host = new AppHost(
            configPath,
            hotkeys,
            dispatcher,
            sink,
            logDirectory: dir.PathFor("logs"));

        var active = 0;
        var maxConcurrent = 0;
        var muted = 0;
        var observedStates = new List<string>();
        var gate = new object();

        host.RegisterHandlers(registry =>
        {
            registry.Register("mic.toggle", new StressDelegateActionHandler("endpoint-mute", async (_, ct) =>
            {
                var current = Interlocked.Increment(ref active);
                StressTestSupport.UpdateMax(ref maxConcurrent, current);
                try
                {
                    await Task.Delay(2, ct).ConfigureAwait(false);
                    var nextMuted = Interlocked.Exchange(ref muted, Volatile.Read(ref muted) == 0 ? 1 : 0) == 0;
                    var label = nextMuted ? "muted" : "unmuted";
                    lock (gate)
                    {
                        observedStates.Add(label);
                    }

                    return ActionHandlerResult.Ok(label);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            }));
        });

        Assert.True(host.Start().Success);

        var completions = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += completions.Enqueue;

        const int toggleCount = 10;
        var combo = HotkeyParser.Parse("Ctrl+Alt+M");

        for (var i = 0; i < toggleCount; i++)
        {
            if (i > 0)
            {
                clock.Advance(window + TimeSpan.FromMilliseconds(1));
            }

            hotkeys.Raise(combo, "mic.toggle");

            var expectedCount = i + 1;
            await StressTestSupport.WaitUntilAsync(
                () => completions.Count >= expectedCount,
                $"toggle #{expectedCount} completion");

            var expectedState = (i % 2 == 0) ? VerifiedActionState.Off : VerifiedActionState.On;
            Assert.Equal(expectedState, host.StatusTracker.GetFamily(ConfigDeviceKind.Microphone).State);
        }

        Assert.Equal(1, Volatile.Read(ref maxConcurrent));
        Assert.Equal(toggleCount, completions.Count);
        Assert.All(completions, c =>
        {
            Assert.Equal(ActionStatus.Ok, c.Result.Status);
            Assert.Null(c.Result.Failure);
        });

        var expectedLabels = Enumerable.Range(0, toggleCount)
            .Select(i => i % 2 == 0 ? "muted" : "unmuted")
            .ToArray();
        Assert.Equal(expectedLabels, observedStates);
        Assert.Equal(toggleCount, sink.Messages.Count);

        host.Shutdown();
    }
}
