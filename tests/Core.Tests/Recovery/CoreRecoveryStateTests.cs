using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Recovery;
using DeviceControl.Core.State;
using DeviceControl.Core.Tests.Actions;
using DeviceControl.Core.Tests.Logging;
using Xunit;

namespace DeviceControl.Core.Tests.Recovery;

public sealed class CoreRecoveryStateTests
{
    [Fact]
    public void NullClientProcessWatcher_ValidatesCallbackAndReturnsNull()
    {
        Assert.Throws<ArgumentNullException>(
            () => NullClientProcessWatcher.Instance.TryWatch(1234, null!));

        Assert.Null(NullClientProcessWatcher.Instance.TryWatch(1234, static () => { }));
    }

    [Fact]
    public async Task Coordinator_WithNullProcessWatcher_HandlesCleanExitAndWatchdogRecoveryInCore()
    {
        using var temp = new TempDirectory();
        var clock = new ManualTimeProvider();
        var sink = new RecordingLogSink();
        var logger = new StructuredLogger(sink, LogLevel.Debug, clock);
        var statePath = Path.Combine(temp.Root, "state.json");
        var store = new StateStore(statePath, logger);

        var micRestorer = new ScriptedRestorer(StateVocabulary.Mic, RestoreAttempt.Restored("unmuted"));
        var cameraRestorer = new ScriptedRestorer(StateVocabulary.Camera, RestoreAttempt.Restored("on"));
        var bluetoothRestorer = new ScriptedRestorer(StateVocabulary.Bluetooth, RestoreAttempt.Restored("on"));
        var registry = new RestorerRegistry();
        registry.Register(micRestorer);
        registry.Register(cameraRestorer);
        registry.Register(bluetoothRestorer);

        var engine = new RestoreEngine(store, registry, logger);
        var options = new RecoveryOptions
        {
            TimeProvider = clock,
            WatchdogTimeout = TimeSpan.FromSeconds(30),
            BootGrace = TimeSpan.FromSeconds(15),
        };

        using var coordinator = new RecoveryCoordinator(store, engine, logger, options);
        await coordinator.InitializeAsync(CancellationToken.None);

        var appInstanceId = Guid.NewGuid();
        var heartbeat = await coordinator.HeartbeatAsync(
            new IpcHeartbeatPayload { AppInstanceId = appInstanceId },
            "uid=1000",
            CancellationToken.None,
            callerProcessId: 4242);

        Assert.False(heartbeat.RestorePending);
        Assert.True(heartbeat.StateUsable);

        var recordMic = await coordinator.RecordAsync(
            new IpcRecordPayload
            {
                ActionId = "mic.off",
                Mechanism = StateVocabulary.Mic,
                PriorState = StateVocabulary.Unmuted,
                RestoreRequired = true,
                PersistOnCleanExit = true,
                PersistOnReboot = false,
            },
            "uid=1000",
            CancellationToken.None);
        Assert.True(recordMic.Succeeded);
        Assert.Equal(1, recordMic.Snapshot.PendingCount);
        Assert.Equal(1, recordMic.Snapshot.PersistedCount);

        var recordCam = await coordinator.RecordAsync(
            new IpcRecordPayload
            {
                ActionId = "camera.off",
                Mechanism = StateVocabulary.Camera,
                PriorState = StateVocabulary.On,
                RestoreRequired = true,
                PersistOnCleanExit = false,
                PersistOnReboot = false,
            },
            "uid=1000",
            CancellationToken.None);
        Assert.True(recordCam.Succeeded);
        Assert.Equal(2, recordCam.Snapshot.PendingCount);
        Assert.Equal(1, recordCam.Snapshot.PersistedCount);

        var cleanExit = await coordinator.RestoreAllAsync(
            "clean-exit",
            RestoreTriggerKind.CleanExit,
            CancellationToken.None);
        Assert.Equal(1, cleanExit.RestoredCount);
        Assert.Equal(1, cleanExit.PersistedCount);
        Assert.Equal(1, cleanExit.RemainingCount);
        Assert.Equal(1, cameraRestorer.Calls);
        Assert.Equal(0, micRestorer.Calls);

        var afterCleanExit = await store.LoadAsync(CancellationToken.None);
        Assert.Equal(StateLoadStatus.Loaded, afterCleanExit.Status);
        var cleanExitRemaining = Assert.Single(afterCleanExit.Document!.Mechanisms);
        Assert.Equal(StateVocabulary.Mic, cleanExitRemaining.Mechanism);

        var recordBluetooth = await coordinator.RecordAsync(
            new IpcRecordPayload
            {
                ActionId = "bluetooth.off",
                Mechanism = StateVocabulary.Bluetooth,
                PriorState = StateVocabulary.On,
                RestoreRequired = true,
                PersistOnCleanExit = true,
                PersistOnReboot = true,
            },
            "uid=1000",
            CancellationToken.None);
        Assert.True(recordBluetooth.Succeeded);

        var recordCamAgain = await coordinator.RecordAsync(
            new IpcRecordPayload
            {
                ActionId = "camera.off",
                Mechanism = StateVocabulary.Camera,
                PriorState = StateVocabulary.On,
                RestoreRequired = true,
                PersistOnCleanExit = false,
                PersistOnReboot = false,
            },
            "uid=1000",
            CancellationToken.None);
        Assert.True(recordCamAgain.Succeeded);

        clock.Advance(TimeSpan.FromSeconds(31));
        await coordinator.TickAsync(CancellationToken.None);

        Assert.Equal(1, micRestorer.Calls);
        Assert.Equal(2, cameraRestorer.Calls);
        Assert.Equal(0, bluetoothRestorer.Calls);

        var loaded = await store.LoadAsync(CancellationToken.None);
        Assert.Equal(StateLoadStatus.Loaded, loaded.Status);
        var remaining = Assert.Single(loaded.Document!.Mechanisms);
        Assert.Equal(StateVocabulary.Bluetooth, remaining.Mechanism);
    }

    private sealed class ScriptedRestorer(string mechanism, RestoreAttempt outcome) : IMechanismRestorer
    {
        public string Mechanism { get; } = mechanism;

        public int Calls { get; private set; }

        public ValueTask<RestoreAttempt> RestoreAsync(
            StateMechanismEntry entry,
            CancellationToken cancellationToken)
        {
            Calls++;
            return ValueTask.FromResult(outcome);
        }
    }
}
