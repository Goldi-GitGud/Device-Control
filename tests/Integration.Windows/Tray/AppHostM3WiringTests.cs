using System.Collections.Concurrent;
using DeviceControl.App.Windows.Actions.Camera;
using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Actions.Network;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Audio;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using DeviceControl.Core.Panic;
using DeviceControl.Core.Status;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Integration.Windows.Mic;
using DeviceControl.Integration.Windows.Recovery;
using DeviceControl.Core.State;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class AppHostM3WiringTests
{
    [Fact]
    public async Task PanicAll_IsWiredByDefault_FansOutInParallel_UpdatesStatusAndEmitsSingleBalloon()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, PanicConfigJson(
                includes: ["mic", "camera", "bluetooth", "wifi", "ethernet"],
                triggers: [("Ctrl+Alt+P", "panic.all")]));

            var hotkeys = new FakeHotkeyProvider();
            var sink = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
            {
                RepeatGuardWindow = TimeSpan.Zero,
            });
            using var host = new AppHost(path, hotkeys, dispatcher, sink, logDirectory: Path.Combine(directory, "logs"));

            var memberIds = new[] { "mic.off", "camera.off", "bluetooth.off", "wifi.off", "ethernet.off" };
            var entered = 0;
            var allEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var memberTriggers = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

            host.RegisterHandlers(registry =>
            {
                foreach (var memberId in memberIds)
                {
                    var id = memberId;
                    registry.Register(id, new DelegateActionHandler("test-" + id, async (ctx, ct) =>
                    {
                        memberTriggers[id] = ctx.Trigger;
                        if (Interlocked.Increment(ref entered) == memberIds.Length)
                        {
                            allEntered.TrySetResult();
                        }

                        await allEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                        return ActionHandlerResult.Ok(VerifiedOffState(id));
                    }));
                }
            });

            var started = host.Start();
            Assert.True(started.Success);
            Assert.True(host.Handlers.TryResolve(PanicActionHandler.ActionId, out var resolved));
            Assert.IsType<PanicActionHandler>(resolved);

            var completions = new ConcurrentBag<ActionCompleted>();
            dispatcher.Completed += completions.Add;

            var statusEvents = new ConcurrentQueue<ActionStatusSnapshot>();
            host.StatusTracker.Changed += statusEvents.Enqueue;

            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+P"), ConfigActionCatalog.PanicAll);

            await WaitUntilAsync(
                () => completions.Any(c => c.ActionId == ConfigActionCatalog.PanicAll),
                "panic.all completion");

            var panicCompleted = Assert.Single(completions, c => c.ActionId == ConfigActionCatalog.PanicAll);
            Assert.Equal(ActionStatus.Ok, panicCompleted.Result.Status);
            Assert.Equal("5/5 off", panicCompleted.Result.VerifiedState);

            Assert.All(memberIds, id => Assert.Equal(AppHost.PanicTrigger, memberTriggers[id]));

            var trackerSnapshot = host.StatusTracker.GetSnapshot();
            Assert.NotNull(trackerSnapshot.LastPanic);
            Assert.Equal(ConfigActionCatalog.PanicAll, trackerSnapshot.LastPanic!.ActionId);
            Assert.Equal(ActionStatus.Ok, trackerSnapshot.LastPanic.Result.Status);

            foreach (var family in ActionStatusSnapshot.V1Families)
            {
                Assert.Equal(VerifiedActionState.Off, trackerSnapshot.Families[family].State);
            }

            Assert.NotEmpty(statusEvents);

            var hostSnapshot = host.Snapshot();
            Assert.Equal("Off: Mic, Cam, BT, WiFi, Eth", hostSnapshot.DeviceStatusSummary);

            var balloon = Assert.Single(sink.Messages);
            Assert.Equal("Lockdown: All off", balloon.Title);
            Assert.Equal("Status: Success\nAll off (5/5): Mic, Camera, Bluetooth, WiFi, Ethernet.", balloon.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PanicAll_HotkeyPress_PassesPanicTimeoutInsteadOfL2Timeout()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, PanicConfigJson(
                includes: ["mic"],
                triggers: [("Ctrl+Alt+P", "panic.all"), ("Ctrl+Alt+C", "camera.off")]));

            var hotkeys = new FakeHotkeyProvider();
            var sink = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
            {
                L2Timeout = TimeSpan.FromMilliseconds(150),
                PanicTimeout = TimeSpan.FromSeconds(2),
                RepeatGuardWindow = TimeSpan.Zero,
            });
            using var host = new AppHost(path, hotkeys, dispatcher, sink, logDirectory: Path.Combine(directory, "logs"));

            host.RegisterHandlers(registry =>
            {
                // Explicitly override panic.all to run for 300ms (> L2Timeout 150ms, < PanicTimeout 2s)
                // to verify OnHotkeyPressed supplies PanicTimeout rather than L2Timeout.
                registry.Register(ConfigActionCatalog.PanicAll, new DelegateActionHandler("panic-slow", async (_, ct) =>
                {
                    await Task.Delay(300, ct);
                    return ActionHandlerResult.Ok("1/1 off");
                }));
                registry.Register("camera.off", new DelegateActionHandler("cam-slow", async (_, ct) =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    return ActionHandlerResult.Ok("1 disabled");
                }));
            });

            Assert.True(host.Start().Success);

            var completions = new ConcurrentQueue<ActionCompleted>();
            dispatcher.Completed += completions.Enqueue;

            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+P"), ConfigActionCatalog.PanicAll);
            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+C"), "camera.off");

            await WaitUntilAsync(
                () => completions.Count >= 2,
                "panic.all and camera.off completions");

            var panicCompleted = Assert.Single(completions, c => c.ActionId == ConfigActionCatalog.PanicAll);
            Assert.Equal(ActionStatus.Ok, panicCompleted.Result.Status);
            Assert.Null(panicCompleted.Result.Failure);

            var cameraCompleted = Assert.Single(completions, c => c.ActionId == "camera.off");
            Assert.Equal(ActionStatus.Failed, cameraCompleted.Result.Status);
            Assert.Equal(ActionFailureKind.TimedOut, cameraCompleted.Result.Failure);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task WifiAndEthernet_HotkeyPress_PassNetworkActionTimeoutInsteadOfL2Timeout()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, PanicConfigJson(
                includes: ["mic"],
                triggers:
                [
                    ("Ctrl+Alt+W", "wifi.toggle"),
                    ("Ctrl+Alt+E", "ethernet.on"),
                    ("Ctrl+Alt+C", "camera.off"),
                ]));

            var hotkeys = new FakeHotkeyProvider();
            var sink = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
            {
                L2Timeout = TimeSpan.FromMilliseconds(150),
                PanicTimeout = TimeSpan.FromSeconds(2),
                RepeatGuardWindow = TimeSpan.Zero,
            });
            using var host = new AppHost(path, hotkeys, dispatcher, sink, logDirectory: Path.Combine(directory, "logs"));

            host.RegisterHandlers(registry =>
            {
                registry.Register("wifi.toggle", new DelegateActionHandler("wifi-slow", async (_, ct) =>
                {
                    await Task.Delay(300, ct);
                    return ActionHandlerResult.Ok("1 enabled");
                }));
                registry.Register("ethernet.on", new DelegateActionHandler("eth-slow", async (_, ct) =>
                {
                    await Task.Delay(300, ct);
                    return ActionHandlerResult.Ok("1 enabled");
                }));
                registry.Register("camera.off", new DelegateActionHandler("cam-slow", async (_, ct) =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    return ActionHandlerResult.Ok("1 disabled");
                }));
            });

            Assert.True(host.Start().Success);

            var completions = new ConcurrentQueue<ActionCompleted>();
            dispatcher.Completed += completions.Enqueue;

            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+W"), "wifi.toggle");
            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+E"), "ethernet.on");
            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+C"), "camera.off");

            await WaitUntilAsync(
                () => completions.Count >= 3,
                "wifi.toggle, ethernet.on, and camera.off completions");

            var wifiCompleted = Assert.Single(completions, c => c.ActionId == "wifi.toggle");
            Assert.Equal(ActionStatus.Ok, wifiCompleted.Result.Status);
            Assert.Null(wifiCompleted.Result.Failure);

            var ethCompleted = Assert.Single(completions, c => c.ActionId == "ethernet.on");
            Assert.Equal(ActionStatus.Ok, ethCompleted.Result.Status);
            Assert.Null(ethCompleted.Result.Failure);

            var cameraCompleted = Assert.Single(completions, c => c.ActionId == "camera.off");
            Assert.Equal(ActionStatus.Failed, cameraCompleted.Result.Status);
            Assert.Equal(ActionFailureKind.TimedOut, cameraCompleted.Result.Failure);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Start_WithEnableRecovery_RegistersCameraAndNetworkHandlersAndCleansUpOnShutdown()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, PanicConfigJson(
                includes: ["mic", "camera"],
                triggers: [("Ctrl+Alt+P", "panic.all")]));

            var hotkeys = new FakeHotkeyProvider();
            var sink = new RecordingNotificationSink();
            var diagnostics = new RecordingDiagnostics();
            using var dispatcher = new ActionDispatcher();
            using var host = new AppHost(
                path,
                hotkeys,
                dispatcher,
                sink,
                diagnostics: diagnostics.Write,
                enableRecovery: true,
                recoveryOptions: new AppRecoveryOptions
                {
                    HeartbeatInterval = TimeSpan.FromSeconds(30),
                    ClientOptions = new IpcClientOptions
                    {
                        PipeName = "DeviceControl.test." + Guid.NewGuid().ToString("N"),
                        ConnectTimeout = TimeSpan.FromMilliseconds(100),
                        RequestTimeout = TimeSpan.FromMilliseconds(200),
                        RestoreRequestTimeout = TimeSpan.FromMilliseconds(200),
                        RequirePrivilegedServer = false,
                    },
                },
                logDirectory: Path.Combine(directory, "logs"));

            var started = host.Start();
            Assert.True(started.Success);

            var handlers = host.Handlers;
            Assert.True(handlers.TryResolve(CameraActionHandler.OffActionId, out var camOff));
            Assert.True(handlers.TryResolve(CameraActionHandler.OnActionId, out var camOn));
            Assert.True(handlers.TryResolve(CameraActionHandler.ToggleActionId, out var camToggle));
            Assert.IsType<CameraActionHandler>(camOff);
            Assert.Same(camOff, camOn);
            Assert.Same(camOff, camToggle);

            foreach (var networkId in NetworkActionHandler.ActionIds)
            {
                Assert.True(handlers.TryResolve(networkId, out var netHandler));
                Assert.IsType<NetworkActionHandler>(netHandler);
            }

            Assert.True(handlers.TryResolve(NetworkActionHandler.WifiOffActionId, out var wifiHandler));
            Assert.True(handlers.TryResolve(NetworkActionHandler.EthernetOffActionId, out var ethernetHandler));
            Assert.NotSame(wifiHandler, ethernetHandler);

            Assert.True(handlers.TryResolve(PanicActionHandler.ActionId, out var panicHandler));
            Assert.IsType<PanicActionHandler>(panicHandler);

            host.Shutdown();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Shutdown_UnsubscribesStatusTrackerFromDispatcher()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, PanicConfigJson(
                includes: ["mic"],
                triggers: [("Ctrl+Alt+M", "mic.off")]));

            var hotkeys = new FakeHotkeyProvider();
            var sink = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
            {
                RepeatGuardWindow = TimeSpan.Zero,
            });
            var host = new AppHost(path, hotkeys, dispatcher, sink, logDirectory: Path.Combine(directory, "logs"));
            Assert.True(host.Start().Success);

            var changeCount = 0;
            host.StatusTracker.Changed += _ => Interlocked.Increment(ref changeCount);

            host.Shutdown();

            // Observe StatusTracker directly via a synthetic completion vs dispatcher:
            // dispatcher is disposed by Shutdown(), so EnqueueAsync throws ObjectDisposedException,
            // and StatusTracker does not receive any additional updates from the dispatcher.
            await Assert.ThrowsAsync<ObjectDisposedException>(() => dispatcher.EnqueueAsync(new ActionRequest
            {
                ActionId = "mic.off",
                DeviceKey = "mic",
                Layer = ActionLayer.L2Device,
                Trigger = "test",
                Handler = new DelegateActionHandler("mic", (_, _) => ValueTask.FromResult(ActionHandlerResult.Ok("muted"))),
            }));

            Assert.Equal(0, Volatile.Read(ref changeCount));
            Assert.Equal(VerifiedActionState.Unknown, host.StatusTracker.GetFamily(ConfigDeviceKind.Microphone).State);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PanicRestore_IsWiredByDefault_DispatchesWithPanicRestoreTimeout_AndReportsUnavailableWhenRecoveryDisabled()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, PanicConfigJson(
                includes: ["mic"],
                triggers: [("Ctrl+Alt+R", ConfigActionCatalog.PanicRestore)]));

            var hotkeys = new FakeHotkeyProvider();
            var sink = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
            {
                L2Timeout = TimeSpan.FromMilliseconds(50),
                RepeatGuardWindow = TimeSpan.Zero,
            });
            using var host = new AppHost(path, hotkeys, dispatcher, sink, enableRecovery: false, logDirectory: Path.Combine(directory, "logs"));

            Assert.True(host.Start().Success);
            Assert.True(host.Handlers.TryResolve(ConfigActionCatalog.PanicRestore, out var defaultHandler));
            Assert.Equal("recovery-restore", defaultHandler.Mechanism);

            var completions = new ConcurrentQueue<ActionCompleted>();
            dispatcher.Completed += completions.Enqueue;

            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+R"), ConfigActionCatalog.PanicRestore);

            await WaitUntilAsync(
                () => completions.Any(c => c.ActionId == ConfigActionCatalog.PanicRestore),
                "panic.restore completion");

            var completed = Assert.Single(completions, c => c.ActionId == ConfigActionCatalog.PanicRestore);
            Assert.Equal(ActionLayer.L2Device, completed.Layer);
            Assert.Equal("panic", completed.DeviceKey);
            Assert.Equal(ActionStatus.Failed, completed.Result.Status);
            Assert.Equal("recovery-restore", completed.Result.Mechanism);
            Assert.Contains("Recovery is not enabled in this session.", completed.Result.Message, StringComparison.Ordinal);

            var balloon = Assert.Single(sink.Messages);
            Assert.Equal("Lockdown: Restore failed", balloon.Title);
            Assert.Contains("Recovery is not enabled in this session.", balloon.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task PanicRestore_HotkeyPress_PassesPanicRestoreTimeoutInsteadOfL2Timeout()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, PanicConfigJson(
                includes: ["mic"],
                triggers: [("Ctrl+Alt+R", ConfigActionCatalog.PanicRestore), ("Ctrl+Alt+C", "camera.off")]));

            var hotkeys = new FakeHotkeyProvider();
            var sink = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
            {
                L2Timeout = TimeSpan.FromMilliseconds(150),
                RepeatGuardWindow = TimeSpan.Zero,
            });
            using var host = new AppHost(path, hotkeys, dispatcher, sink, logDirectory: Path.Combine(directory, "logs"));

            host.RegisterHandlers(registry =>
            {
                // Override panic.restore to take 300ms (> L2Timeout 150ms, < PanicRestoreTimeout 35s).
                registry.Register(ConfigActionCatalog.PanicRestore, new DelegateActionHandler("restore-slow", async (_, ct) =>
                {
                    await Task.Delay(300, ct);
                    return ActionHandlerResult.Ok("restored 1", "Restored 1 change(s); nothing is left to restore.");
                }));
                registry.Register("camera.off", new DelegateActionHandler("cam-slow", async (_, ct) =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    return ActionHandlerResult.Ok("1 disabled");
                }));
            });

            Assert.True(host.Start().Success);
            Assert.Equal(TimeSpan.FromSeconds(35), AppHost.PanicRestoreTimeout);

            var completions = new ConcurrentQueue<ActionCompleted>();
            dispatcher.Completed += completions.Enqueue;

            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+R"), ConfigActionCatalog.PanicRestore);
            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+C"), "camera.off");

            await WaitUntilAsync(
                () => completions.Count >= 2,
                "panic.restore and camera.off completions");

            var restoreCompleted = Assert.Single(completions, c => c.ActionId == ConfigActionCatalog.PanicRestore);
            Assert.Equal(ActionStatus.Ok, restoreCompleted.Result.Status);
            Assert.Null(restoreCompleted.Result.Failure);

            var cameraCompleted = Assert.Single(completions, c => c.ActionId == "camera.off");
            Assert.Equal(ActionStatus.Failed, cameraCompleted.Result.Status);
            Assert.Equal(ActionFailureKind.TimedOut, cameraCompleted.Result.Failure);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void NetworkTimeoutNesting_AllowsPnputilVerificationAndRecoveryBeforeOuterCancels()
    {
        Assert.Equal(TimeSpan.FromSeconds(26), AppHost.NetworkActionTimeout);
        Assert.True(DeviceControl.Service.Windows.Ipc.IpcServerOptions.Default.ActionTimeout < AppHost.NetworkActionTimeout);
        Assert.True(AppHost.NetworkActionTimeout < DeviceControl.App.Windows.Actions.IpcActionChannel.RequestTimeout);
    }

    [Fact]
    public void RecoveryShutdownTimeout_Matches35SecondBudget()
    {
        Assert.Equal(TimeSpan.FromSeconds(35), AppHost.RecoveryShutdownTimeout);
    }

    [Fact]
    public Task RestoreAllAsync_DisarmsRegisteredMicGuard() =>
        VerifyHostDisarmsMicGuardAsync(async host => _ = await host.RestoreAllAsync(CancellationToken.None));

    [Fact]
    public Task Shutdown_DisarmsRegisteredMicGuard() =>
        VerifyHostDisarmsMicGuardAsync(host =>
        {
            host.Shutdown();
            return Task.CompletedTask;
        });

    private static async Task VerifyHostDisarmsMicGuardAsync(Func<AppHost, Task> disarmAction)
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, PanicConfigJson(
                includes: ["mic"],
                triggers: [("Ctrl+Alt+M", MicActionHandler.OffActionId)]));

            var source = new FakeCaptureEndpointSource();
            var endpoint = new FakeCaptureEndpoint("ep-a");
            source.Endpoints.Add(endpoint);
            using var micHandler = new MicActionHandler(
                source,
                guardInterval: TimeSpan.Zero,
                mute: new CaptureEndpointMute(TimeSpan.Zero, TimeSpan.FromMilliseconds(1), TimeSpan.Zero, _ => { }));

            var hotkeys = new FakeHotkeyProvider();
            var sink = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
            {
                RepeatGuardWindow = TimeSpan.Zero,
            });
            using var host = new AppHost(path, hotkeys, dispatcher, sink, logDirectory: Path.Combine(directory, "logs"));
            host.RegisterHandlers(registry =>
            {
                registry.Register(MicActionHandler.OffActionId, micHandler);
                registry.Register(MicActionHandler.OnActionId, micHandler);
                registry.Register(MicActionHandler.ToggleActionId, micHandler);
            });

            Assert.True(host.Start().Success);

            var completions = new ConcurrentQueue<ActionCompleted>();
            dispatcher.Completed += completions.Enqueue;

            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+M"), MicActionHandler.OffActionId);

            await WaitUntilAsync(
                () => completions.Any(c => c.ActionId == MicActionHandler.OffActionId),
                "mic.off completion");
            Assert.True(endpoint.IsMuted);

            await disarmAction(host);

            endpoint.ForceState(false);
            micHandler.RunGuardNow();

            Assert.False(endpoint.IsMuted);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ServiceSideRestoreWhileAlive_DisarmsMicGuardUnmutesRaceReMuteAndClearsStatusTracker()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, PanicConfigJson(
                includes: ["mic"],
                triggers: [("Ctrl+Alt+M", MicActionHandler.OffActionId)]));

            var source = new FakeCaptureEndpointSource();
            var endpoint = new FakeCaptureEndpoint("ep-a");
            source.Endpoints.Add(endpoint);
            using var micHandler = new MicActionHandler(
                source,
                guardInterval: TimeSpan.Zero,
                mute: new CaptureEndpointMute(TimeSpan.Zero, TimeSpan.FromMilliseconds(1), TimeSpan.Zero, _ => { }));

            using var harness = new RecoveryHarness();
            await harness.Coordinator.InitializeAsync();

            harness.AnswerMic(_ =>
            {
                endpoint.ForceState(false);
                // Reproduce the 0-10s race where the 2-second mic guard fires right after
                // service-side unmute before the next heartbeat reconciles the app.
                micHandler.RunGuardNow();
                return RestoreAttempt.Restored("unmuted 1 endpoint");
            });

            await using var server = await RunningIpcServer.StartAsync(
                recovery: () => harness.Coordinator);

            var hotkeys = new FakeHotkeyProvider();
            var sink = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
            {
                RepeatGuardWindow = TimeSpan.Zero,
            });
            using var host = new AppHost(
                path,
                hotkeys,
                dispatcher,
                sink,
                enableRecovery: true,
                recoveryOptions: new AppRecoveryOptions
                {
                    HeartbeatInterval = TimeSpan.FromMilliseconds(50),
                    RecordRetryInterval = TimeSpan.FromMilliseconds(20),
                    MaxRecordRetryInterval = TimeSpan.FromMilliseconds(100),
                    ClientOptions = new IpcClientOptions
                    {
                        PipeName = server.PipeName,
                        ConnectTimeout = TimeSpan.FromSeconds(2),
                        RequestTimeout = TimeSpan.FromSeconds(5),
                        InitialReconnectDelay = TimeSpan.FromMilliseconds(10),
                        MaxReconnectDelay = TimeSpan.FromMilliseconds(50),
                        RequirePrivilegedServer = false,
                    },
                },
                logDirectory: Path.Combine(directory, "logs"));
            host.RegisterHandlers(registry =>
            {
                registry.Register(MicActionHandler.OffActionId, micHandler);
                registry.Register(MicActionHandler.OnActionId, micHandler);
                registry.Register(MicActionHandler.ToggleActionId, micHandler);
            });

            Assert.True(host.Start().Success);

            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+M"), MicActionHandler.OffActionId);

            await WaitUntilAsync(
                () => endpoint.IsMuted && harness.Coordinator.Snapshot().PendingCount == 1,
                "mic.off to record on the service");

            var report = await harness.Coordinator.RestoreAllAsync("watchdog-timeout", CancellationToken.None);
            Assert.True(report.IsComplete);
            Assert.True(endpoint.IsMuted);

            await WaitUntilAsync(
                () => !endpoint.IsMuted
                    && host.StatusTracker.GetFamily(ConfigDeviceKind.Microphone).State == VerifiedActionState.On,
                "heartbeat reconciliation to disarm guard, unmute race re-mute, and update StatusTracker");

            micHandler.RunGuardNow();
            Assert.False(endpoint.IsMuted);

            host.Shutdown();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Shutdown_DrainsInFlightDispatcherActionBeforeCleanExitRestore()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, PanicConfigJson(
                includes: ["mic"],
                triggers: [("Ctrl+Alt+M", MicActionHandler.OffActionId)]));

            var actionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseAction = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var endpointMuted = false;

            using var harness = new RecoveryHarness();
            await harness.Coordinator.InitializeAsync();
            harness.AnswerMic(_ =>
            {
                endpointMuted = false;
                return RestoreAttempt.Restored("unmuted 1 endpoint");
            });

            await using var server = await RunningIpcServer.StartAsync(
                recovery: () => harness.Coordinator);

            var hotkeys = new FakeHotkeyProvider();
            var sink = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
            {
                RepeatGuardWindow = TimeSpan.Zero,
            });
            using var host = new AppHost(
                path,
                hotkeys,
                dispatcher,
                sink,
                enableRecovery: true,
                recoveryOptions: new AppRecoveryOptions
                {
                    HeartbeatInterval = TimeSpan.FromMilliseconds(50),
                    RecordRetryInterval = TimeSpan.FromMilliseconds(20),
                    MaxRecordRetryInterval = TimeSpan.FromMilliseconds(100),
                    ClientOptions = new IpcClientOptions
                    {
                        PipeName = server.PipeName,
                        ConnectTimeout = TimeSpan.FromSeconds(2),
                        RequestTimeout = TimeSpan.FromSeconds(5),
                        RequirePrivilegedServer = false,
                    },
                },
                logDirectory: Path.Combine(directory, "logs"));

            host.RegisterHandlers(registry =>
            {
                var offHandler = new DelegateActionHandler("endpoint-mute", async (_, _) =>
                {
                    actionStarted.TrySetResult();
                    await releaseAction.Task.ConfigureAwait(false);
                    endpointMuted = true;
                    return ActionHandlerResult.FromItems(
                        "muted 1/1 endpoint(s)",
                        [
                            new ActionItemResult
                            {
                                ItemId = "ep-a",
                                Status = ActionStatus.Ok,
                                PriorState = "unmuted",
                                VerifiedState = "muted",
                                Message = "muted",
                            },
                        ],
                        "MIC off (endpoint-mute)");
                });
                var onHandler = new DelegateActionHandler("endpoint-mute", (_, _) =>
                {
                    endpointMuted = false;
                    return ValueTask.FromResult(ActionHandlerResult.Ok("unmuted", "MIC on (endpoint-mute)"));
                });

                registry.Register(MicActionHandler.OffActionId, offHandler);
                registry.Register(MicActionHandler.ToggleActionId, offHandler);
                registry.Register(MicActionHandler.OnActionId, onHandler);
            });

            Assert.True(host.Start().Success);

            hotkeys.Raise(HotkeyParser.Parse("Ctrl+Alt+M"), MicActionHandler.OffActionId);
            await actionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var shutdownTask = Task.Run(host.Shutdown);
            await Task.Delay(50);
            Assert.False(shutdownTask.IsCompleted);

            releaseAction.TrySetResult();
            await shutdownTask.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.False(endpointMuted);
            Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string VerifiedOffState(string actionId) =>
        actionId switch
        {
            "mic.off" => "muted",
            "bluetooth.off" => "off",
            _ => "1 disabled",
        };

    private static string PanicConfigJson(
        string[] includes,
        params (string Hotkey, string Action)[] triggers)
    {
        var includeJson = string.Join(",", includes.Select(item => $"\"{item}\""));
        var triggerJson = string.Join(
            ",",
            triggers.Select(trigger => $"{{\"hotkey\":\"{trigger.Hotkey}\",\"action\":\"{trigger.Action}\"}}"));

        return "{\"schemaVersion\":1,"
            + "\"settings\":{\"logging\":{\"level\":\"info\"},\"autostart\":false,"
            + "\"panic\":{\"includes\":[" + includeJson + "]}},"
            + "\"actions\":[],"
            + "\"triggers\":[" + triggerJson + "]}";
    }

    private static string NewTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "DeviceControl.M3W." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.Fail("Timed out waiting for " + description + ".");
    }

    private sealed class DelegateActionHandler : IActionHandler
    {
        private readonly Func<ActionContext, CancellationToken, ValueTask<ActionHandlerResult>> execute;

        public DelegateActionHandler(
            string mechanism,
            Func<ActionContext, CancellationToken, ValueTask<ActionHandlerResult>> execute)
        {
            Mechanism = mechanism;
            this.execute = execute;
        }

        public string Mechanism { get; }

        public ValueTask<ActionHandlerResult> ExecuteAsync(
            ActionContext context,
            CancellationToken cancellationToken) =>
            execute(context, cancellationToken);
    }
}
