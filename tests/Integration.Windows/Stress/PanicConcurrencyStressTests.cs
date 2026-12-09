using System.Collections.Concurrent;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Status;
using DeviceControl.Integration.Windows.Tray;
using Xunit;

namespace DeviceControl.Integration.Windows.Stress;

[Collection(StressCollection.Name)]
public sealed class PanicConcurrencyStressTests
{
    [Fact]
    public async Task PanicAll_WhileMicAndCameraTogglesInFlight_DisjointFamiliesFinishAndSerializedCutEndsAllOff()
    {
        using var dir = new TempStressDirectory("panic-midflight");
        var configPath = dir.PathFor("config.json");
        File.WriteAllText(
            configPath,
            StressTestSupport.BuildConfigJson(
                includes: ["mic", "camera", "bluetooth", "wifi", "ethernet"],
                triggers:
                [
                    ("Ctrl+Alt+M", "mic.toggle"),
                    ("Ctrl+Alt+C", "camera.toggle"),
                    ("Ctrl+Alt+P", "panic.all"),
                ]));

        var hotkeys = new FakeHotkeyProvider();
        var sink = new RecordingNotificationSink();
        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
        {
            RepeatGuardWindow = TimeSpan.Zero,
        });
        using var host = new AppHost(
            configPath,
            hotkeys,
            dispatcher,
            sink,
            logDirectory: dir.PathFor("logs"));

        var micToggleStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cameraToggleStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseMicToggle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCameraToggle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disjointAllFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var disjointCompleted = 0;
        var micOffStarted = 0;
        var cameraOffStarted = 0;
        var executionOrder = new List<string>();
        var orderGate = new object();

        void RecordOrder(string entry)
        {
            lock (orderGate)
            {
                executionOrder.Add(entry);
            }
        }

        host.RegisterHandlers(registry =>
        {
            registry.Register("mic.toggle", new StressDelegateActionHandler("endpoint-mute", async (_, ct) =>
            {
                micToggleStarted.TrySetResult();
                await releaseMicToggle.Task.WaitAsync(StressTestSupport.WaitTimeout, ct).ConfigureAwait(false);
                RecordOrder("mic.toggle:done");
                return ActionHandlerResult.Ok("unmuted");
            }));

            registry.Register("camera.toggle", new StressDelegateActionHandler("device-disable", async (_, ct) =>
            {
                cameraToggleStarted.TrySetResult();
                await releaseCameraToggle.Task.WaitAsync(StressTestSupport.WaitTimeout, ct).ConfigureAwait(false);
                RecordOrder("camera.toggle:done");
                return ActionHandlerResult.Ok("1 enabled");
            }));

            registry.Register("mic.off", new StressDelegateActionHandler("endpoint-mute", (_, _) =>
            {
                Interlocked.Increment(ref micOffStarted);
                RecordOrder("mic.off:start");
                return ValueTask.FromResult(ActionHandlerResult.Ok("muted"));
            }));

            registry.Register("camera.off", new StressDelegateActionHandler("device-disable", (_, _) =>
            {
                Interlocked.Increment(ref cameraOffStarted);
                RecordOrder("camera.off:start");
                return ValueTask.FromResult(ActionHandlerResult.Ok("1 disabled"));
            }));

            foreach (var disjointId in new[] { "bluetooth.off", "wifi.off", "ethernet.off" })
            {
                var id = disjointId;
                registry.Register(id, new StressDelegateActionHandler("test-" + id, async (_, ct) =>
                {
                    await Task.Delay(5, ct).ConfigureAwait(false);
                    RecordOrder(id + ":done");
                    if (Interlocked.Increment(ref disjointCompleted) == 3)
                    {
                        disjointAllFinished.TrySetResult();
                    }

                    return ActionHandlerResult.Ok(StressTestSupport.VerifiedOffState(id));
                }));
            }
        });

        Assert.True(host.Start().Success);

        var completions = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += completions.Enqueue;

        hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle");
        hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+C"), "camera.toggle");

        await Task.WhenAll(micToggleStarted.Task, cameraToggleStarted.Task)
            .WaitAsync(StressTestSupport.WaitTimeout);

        // Trigger panic.all while mic.toggle and camera.toggle are still blocked in flight.
        hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+P"), ConfigActionCatalog.PanicAll);

        await disjointAllFinished.Task.WaitAsync(StressTestSupport.WaitTimeout);

        // Disjoint families completed while mic.off and camera.off remained serialized behind active toggles.
        Assert.Equal(0, Volatile.Read(ref micOffStarted));
        Assert.Equal(0, Volatile.Read(ref cameraOffStarted));

        releaseMicToggle.TrySetResult();
        releaseCameraToggle.TrySetResult();

        await StressTestSupport.WaitUntilAsync(
            () => completions.Any(c => c.ActionId == ConfigActionCatalog.PanicAll)
                  && completions.Any(c => c.ActionId == "mic.toggle")
                  && completions.Any(c => c.ActionId == "camera.toggle"),
            "panic.all and held toggle completions");

        var panicCompleted = Assert.Single(completions, c => c.ActionId == ConfigActionCatalog.PanicAll);
        Assert.Equal(ActionStatus.Ok, panicCompleted.Result.Status);
        Assert.Null(panicCompleted.Result.Failure);
        Assert.Equal("5/5 off", panicCompleted.Result.VerifiedState);

        lock (orderGate)
        {
            var micToggleIdx = executionOrder.IndexOf("mic.toggle:done");
            var micOffIdx = executionOrder.IndexOf("mic.off:start");
            Assert.True(micToggleIdx >= 0 && micOffIdx > micToggleIdx, "mic.off must run after mic.toggle finishes.");

            var camToggleIdx = executionOrder.IndexOf("camera.toggle:done");
            var camOffIdx = executionOrder.IndexOf("camera.off:start");
            Assert.True(camToggleIdx >= 0 && camOffIdx > camToggleIdx, "camera.off must run after camera.toggle finishes.");
        }

        var snapshot = host.StatusTracker.GetSnapshot();
        foreach (var family in ActionStatusSnapshot.V1Families)
        {
            Assert.Equal(VerifiedActionState.Off, snapshot.Families[family].State);
        }

        Assert.Equal("Off: Mic, Cam, BT, WiFi, Eth", host.Snapshot().DeviceStatusSummary);

        var panicBalloon = Assert.Single(sink.Messages, m => m.Title.StartsWith("Lockdown:", StringComparison.Ordinal));
        Assert.Equal("Lockdown: All off", panicBalloon.Title);
        Assert.Equal("Status: Success\nAll off (5/5): Mic, Camera, Bluetooth, WiFi, Ethernet.", panicBalloon.Message);
        Assert.DoesNotContain(
            sink.Messages,
            m => m.Title.EndsWith(".off", StringComparison.Ordinal));

        host.Shutdown();
    }

    [Fact]
    public async Task PanicAll_RapidRepeatedTriggers_SuppressesInsideWindowAndExecutesAfterWindow()
    {
        using var dir = new TempStressDirectory("panic-repeat");
        var configPath = dir.PathFor("config.json");
        File.WriteAllText(
            configPath,
            StressTestSupport.BuildConfigJson(
                includes: ["mic", "camera", "bluetooth", "wifi", "ethernet"],
                triggers: [("Ctrl+Alt+P", "panic.all")]));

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

        var memberCalls = 0;
        host.RegisterHandlers(registry =>
        {
            foreach (var id in new[] { "mic.off", "camera.off", "bluetooth.off", "wifi.off", "ethernet.off" })
            {
                var actionId = id;
                registry.Register(actionId, new StressDelegateActionHandler("test-" + actionId, (_, _) =>
                {
                    Interlocked.Increment(ref memberCalls);
                    return ValueTask.FromResult(ActionHandlerResult.Ok(StressTestSupport.VerifiedOffState(actionId)));
                }));
            }
        });

        Assert.True(host.Start().Success);

        var panicCompletions = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += completed =>
        {
            if (completed.ActionId == ConfigActionCatalog.PanicAll)
            {
                panicCompletions.Enqueue(completed);
            }
        };

        var combo = HotkeyParser.Parse("Ctrl+Alt+P");
        const int burstCount = 10;
        for (var i = 0; i < burstCount; i++)
        {
            hotkeys.Raise(combo, ConfigActionCatalog.PanicAll);
        }

        await StressTestSupport.WaitUntilAsync(
            () => panicCompletions.Count == burstCount,
            "all 10 rapid panic.all completions");

        Assert.Single(panicCompletions, c => c.Result.Status == ActionStatus.Ok && c.Result.Failure is null);
        Assert.Equal(
            burstCount - 1,
            panicCompletions.Count(c => c.Result.Failure == ActionFailureKind.SuppressedByRepeatGuard));
        Assert.Equal(5, Volatile.Read(ref memberCalls));
        Assert.Single(sink.Messages, m => m.Title == "Lockdown: All off");

        clock.Advance(window + TimeSpan.FromMilliseconds(1));
        hotkeys.Raise(combo, ConfigActionCatalog.PanicAll);

        await StressTestSupport.WaitUntilAsync(
            () => panicCompletions.Count == burstCount + 1,
            "post-window panic.all completion");

        Assert.Equal(2, panicCompletions.Count(c => c.Result.Status == ActionStatus.Ok && c.Result.Failure is null));
        Assert.Equal(10, Volatile.Read(ref memberCalls));
        Assert.Equal(2, sink.Messages.Count(m => m.Title == "Lockdown: All off"));

        host.Shutdown();
    }
}
