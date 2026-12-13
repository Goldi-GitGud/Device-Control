using DeviceControl.Core.Ipc;
using DeviceControl.Core.Recovery;
using DeviceControl.Integration.Windows.State;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Core.State;
using Xunit;

namespace DeviceControl.Integration.Windows.Recovery;

public sealed class RecoveryCoordinatorTests
{
    private const string NewerSchema =
        "{\"schemaVersion\":3,\"writtenAtUtc\":\"2026-11-01T00:00:00+00:00\","
        + "\"appInstanceId\":\"9f1c2b7e-4a55-4c2e-9a1f-6d3f0c2b8e11\","
        + "\"devices\":[],\"mechanisms\":[],\"firewallRules\":[]}";

    private static async Task SeedMicAsync(RecoveryHarness harness) =>
        await harness.Store.SaveAsync(
            StateTestDirectory.Document(
                new StateMechanismEntry
                {
                    Mechanism = StateVocabulary.Mic,
                    PriorState = StateVocabulary.Unmuted,
                    ActionId = "mic.off",
                }));

    [Fact]
    public async Task Initialize_OnAnAbsentFile_IsUsableAndHasNothingPending()
    {
        using var harness = new RecoveryHarness();

        await harness.Coordinator.InitializeAsync();

        var snapshot = harness.Coordinator.Snapshot();
        Assert.True(snapshot.StateUsable);
        Assert.False(snapshot.RestorePending);
        Assert.Equal(0, snapshot.PendingCount);
    }

    [Fact]
    public async Task Record_StoresTheMechanismAndKeepsTheFileRestorable()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        var result = await harness.RecordMicAsync();

        Assert.True(result.Succeeded);
        Assert.True(result.Snapshot.RestorePending);
        Assert.Equal(1, result.Snapshot.PendingCount);

        var load = await harness.LoadAsync();
        var entry = Assert.Single(load.Document.Mechanisms);
        Assert.Equal(StateVocabulary.Mic, entry.Mechanism);
        Assert.Equal(StateVocabulary.Unmuted, entry.PriorState);
        Assert.Equal("mic.off", entry.ActionId);
    }

    [Fact]
    public async Task Record_WithRestoreNotRequired_RemovesTheEarlierRecord()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();

        var result = await harness.RecordMicAsync(
            restoreRequired: false,
            priorState: StateVocabulary.Unmuted,
            actionId: "mic.on");

        Assert.True(result.Succeeded);
        Assert.Equal(0, result.Snapshot.PendingCount);
        Assert.Empty((await harness.LoadAsync()).Document.Mechanisms);
    }

    [Fact]
    public async Task Record_WithAWrongMechanismKey_IsRefusedAsAnInvalidRequest()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        var result = await harness.RecordMicAsync(mechanism: "Mic");

        Assert.False(result.Succeeded);
        Assert.True(result.InvalidRequest);
        Assert.Empty((await harness.LoadAsync()).Document.Mechanisms);
    }

    [Fact]
    public async Task Record_WithAWrongPriorState_IsRefusedAsAnInvalidRequest()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        var result = await harness.RecordMicAsync(priorState: "Open");

        Assert.False(result.Succeeded);
        Assert.True(result.InvalidRequest);
    }

    [Fact]
    public async Task Tick_BeforeTheBootGraceExpires_LeavesTheRecordAlone()
    {
        using var harness = new RecoveryHarness();
        await SeedMicAsync(harness);
        await harness.Coordinator.InitializeAsync();

        harness.Clock.Advance(TimeSpan.FromSeconds(100));
        await harness.Coordinator.TickAsync();

        Assert.Empty(harness.Mic.Calls);
        Assert.Equal(1, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task Tick_WhenTheBootGraceExpires_RestoresAndClearsTheRecord()
    {
        using var harness = new RecoveryHarness();
        await SeedMicAsync(harness);
        await harness.Coordinator.InitializeAsync();

        harness.Clock.Advance(TimeSpan.FromSeconds(121));
        await harness.Coordinator.TickAsync();

        Assert.Single(harness.Mic.Calls);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
        Assert.Equal(StateLoadStatus.Absent, (await harness.LoadAsync()).Status);
    }

    [Fact]
    public async Task Heartbeat_ExtendsTheWatchdogDeadline()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();

        harness.Clock.Advance(TimeSpan.FromSeconds(50));
        await harness.HeartbeatAsync(Guid.NewGuid());

        harness.Clock.Advance(TimeSpan.FromSeconds(50));
        await harness.Coordinator.TickAsync();
        Assert.Empty(harness.Mic.Calls);

        harness.Clock.Advance(TimeSpan.FromSeconds(11));
        await harness.Coordinator.TickAsync();
        Assert.Single(harness.Mic.Calls);
    }

    [Fact]
    public async Task Heartbeat_FromANewAppInstance_RestoresWhatTheOldInstanceLeft()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();

        var first = Guid.NewGuid();
        await harness.HeartbeatAsync(first);
        await harness.HeartbeatAsync(first);
        Assert.Empty(harness.Mic.Calls);

        var second = Guid.NewGuid();
        await harness.HeartbeatAsync(second);

        Assert.Single(harness.Mic.Calls);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task ARecordAfterANewInstance_IsNotUndoneByThatInstanceSHeartbeat()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();

        var first = Guid.NewGuid();
        await harness.HeartbeatAsync(first);

        var second = Guid.NewGuid();
        await harness.HeartbeatAsync(second);
        Assert.Single(harness.Mic.Calls);

        // The new app makes its own cut: the file now names this instance, so its own heartbeat
        // is not a replacement and must leave the record alone.
        await harness.RecordMicAsync();
        await harness.HeartbeatAsync(second);

        Assert.Single(harness.Mic.Calls);
        Assert.Equal(1, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task ANewInstanceWhoseRestoreFails_IsNotRetriedOnEveryHeartbeat()
    {
        using var harness = new RecoveryHarness(_ => RestoreAttempt.Failed("device busy"));
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();

        var first = Guid.NewGuid();
        await harness.HeartbeatAsync(first);

        var second = Guid.NewGuid();
        await harness.HeartbeatAsync(second);
        await harness.HeartbeatAsync(second);

        // One attempt for the replacement; the retry interval owns the record from then on.
        Assert.Single(harness.Mic.Calls);
        Assert.Equal(1, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task ManualRestore_RunsOnceAndClearsEverything()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();

        var report = await harness.Coordinator.RestoreAllAsync("manual", CancellationToken.None);

        Assert.True(report.IsComplete);
        Assert.Equal(1, report.RestoredCount);
        Assert.Equal(0, report.RemainingCount);
        Assert.Single(harness.Mic.Calls);
    }

    [Fact]
    public async Task Restore_ThatFails_KeepsTheRecordAndWaitsForTheRetryInterval()
    {
        using var harness = new RecoveryHarness(
            _ => RestoreAttempt.Failed("device busy"));
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();

        var report = await harness.Coordinator.RestoreAllAsync("manual", CancellationToken.None);
        Assert.Equal(1, report.FailedCount);
        Assert.Equal(1, report.RemainingCount);
        Assert.Single(harness.Mic.Calls);

        harness.AnswerMic(_ => RestoreAttempt.Restored("unmuted"));

        harness.Clock.Advance(TimeSpan.FromSeconds(29));
        await harness.Coordinator.TickAsync();
        Assert.Single(harness.Mic.Calls);

        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        await harness.Coordinator.TickAsync();
        Assert.Equal(2, harness.Mic.Calls.Count);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task ANewerStateFile_IsNeitherReadNorOverwritten()
    {
        using var harness = new RecoveryHarness();
        harness.Directory.WriteState(NewerSchema);

        await harness.Coordinator.InitializeAsync();
        Assert.False(harness.Coordinator.Snapshot().StateUsable);

        var result = await harness.RecordMicAsync();
        Assert.False(result.Succeeded);
        Assert.False(result.InvalidRequest);

        harness.Clock.Advance(TimeSpan.FromHours(1));
        await harness.Coordinator.TickAsync();

        Assert.Empty(harness.Mic.Calls);
        Assert.Equal(NewerSchema, File.ReadAllText(harness.Directory.StatePath));
        Assert.Contains(
            harness.Logger.Entries,
            entry => entry.Event == "recovery.state_refused");
    }

    [Fact]
    public async Task ATransientRefusedRestore_DoesNotDisableTheWatchdogForever()
    {
        using var harness = new RecoveryHarness();
        await SeedMicAsync(harness);
        await harness.Coordinator.InitializeAsync();

        // A backup or antivirus scan holding the file makes the load fail; the pass is refused
        // and the record is left alone.
        using (var locked = new FileStream(
                   harness.Directory.StatePath,
                   FileMode.Open,
                   FileAccess.Read,
                   FileShare.None))
        {
            harness.Clock.Advance(TimeSpan.FromSeconds(121));
            await harness.Coordinator.TickAsync();
        }

        Assert.False(harness.Coordinator.Snapshot().StateUsable);
        Assert.Empty(harness.Mic.Calls);

        // The lock is gone while the service keeps running: the watchdog must try again.
        harness.Clock.Advance(TimeSpan.FromSeconds(31));
        await harness.Coordinator.TickAsync();

        Assert.True(harness.Coordinator.Snapshot().StateUsable);
        Assert.Single(harness.Mic.Calls);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task ClientProcessExit_WithPendingRecord_RestoresImmediatelyViaRunLoop()
    {
        var watcher = new FakeClientProcessWatcher();
        var restoredSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var harness = new RecoveryHarness(
            _ =>
            {
                restoredSignal.TrySetResult();
                return RestoreAttempt.Restored("unmuted");
            },
            processWatcher: watcher);

        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();
        await harness.HeartbeatAsync(Guid.NewGuid(), callerProcessId: 4242);

        var watch = Assert.Single(watcher.CreatedWatches);
        Assert.Equal(4242u, watch.ProcessId);

        using var loopCts = new CancellationTokenSource();
        var runTask = harness.Coordinator.RunAsync(loopCts.Token);
        try
        {
            watch.TriggerExit();
            await restoredSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            loopCts.Cancel();
            await runTask;
        }

        Assert.Single(harness.Mic.Calls);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
        Assert.True(watch.IsDisposed);
        Assert.Contains(
            harness.Logger.Entries,
            entry => entry.Event == "recovery.client_exited"
                && entry.Message is not null
                && entry.Message.Contains("client-process-exited", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ClientProcessExit_WithNoPendingRecord_ReleasesWatchWithoutRestoring()
    {
        var watcher = new FakeClientProcessWatcher();
        using var harness = new RecoveryHarness(processWatcher: watcher);
        await harness.Coordinator.InitializeAsync();
        await harness.HeartbeatAsync(Guid.NewGuid(), callerProcessId: 4242);

        var watch = Assert.Single(watcher.CreatedWatches);
        watch.TriggerExit();
        await harness.Coordinator.TickAsync();

        Assert.Empty(harness.Mic.Calls);
        Assert.True(watch.IsDisposed);
        Assert.Contains(
            harness.Logger.Entries,
            entry => entry.Event == "recovery.client_exited_clean");
    }

    [Fact]
    public async Task ClientProcessExit_WhenRestorerFails_RespectsRetryInterval()
    {
        var watcher = new FakeClientProcessWatcher();
        using var harness = new RecoveryHarness(
            _ => RestoreAttempt.Failed("device busy"),
            processWatcher: watcher);
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();
        await harness.HeartbeatAsync(Guid.NewGuid(), callerProcessId: 4242);

        var watch = Assert.Single(watcher.CreatedWatches);
        watch.TriggerExit();
        await harness.Coordinator.TickAsync();

        Assert.Single(harness.Mic.Calls);
        Assert.Equal(1, harness.Coordinator.Snapshot().PendingCount);
        Assert.True(watch.IsDisposed);

        await harness.Coordinator.TickAsync();
        Assert.Single(harness.Mic.Calls);

        harness.AnswerMic(_ => RestoreAttempt.Restored("unmuted"));
        harness.Clock.Advance(TimeSpan.FromSeconds(31));
        await harness.Coordinator.TickAsync();

        Assert.Equal(2, harness.Mic.Calls.Count);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task ClientProcessExit_StaleCallbackAfterNewInstance_IsIgnored()
    {
        var watcher = new FakeClientProcessWatcher();
        using var harness = new RecoveryHarness(processWatcher: watcher);
        await harness.Coordinator.InitializeAsync();

        var first = Guid.NewGuid();
        await harness.HeartbeatAsync(first, callerProcessId: 1111);
        var staleCallback = watcher.CapturedCallbacks[0];

        var second = Guid.NewGuid();
        await harness.HeartbeatAsync(second, callerProcessId: 2222);
        await harness.RecordMicAsync();

        staleCallback();
        await harness.Coordinator.TickAsync();

        Assert.Empty(harness.Mic.Calls);
        Assert.Equal(1, harness.Coordinator.Snapshot().PendingCount);
        Assert.True(watcher.CreatedWatches[0].IsDisposed);
        Assert.False(watcher.CreatedWatches[1].IsDisposed);
    }

    [Fact]
    public async Task ClientProcessWatchFailure_FallsBackToWatchdogTimeout()
    {
        var watcher = new FakeClientProcessWatcher { ReturnNull = true };
        using var harness = new RecoveryHarness(processWatcher: watcher);
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();
        await harness.HeartbeatAsync(Guid.NewGuid(), callerProcessId: 4242);

        Assert.Empty(watcher.CreatedWatches);
        Assert.Contains(
            harness.Logger.Entries,
            entry => entry.Event == "recovery.process_watch_failed");

        harness.Clock.Advance(TimeSpan.FromSeconds(61));
        await harness.Coordinator.TickAsync();

        Assert.Single(harness.Mic.Calls);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task RepeatedHeartbeatsFromSameProcess_ReuseSingleWatch()
    {
        var watcher = new FakeClientProcessWatcher();
        using var harness = new RecoveryHarness(processWatcher: watcher);
        await harness.Coordinator.InitializeAsync();

        var instanceId = Guid.NewGuid();
        await harness.HeartbeatAsync(instanceId, callerProcessId: 4242);
        await harness.HeartbeatAsync(instanceId, callerProcessId: 4242);

        var watch = Assert.Single(watcher.CreatedWatches);
        Assert.False(watch.IsDisposed);
    }

    [Fact]
    public async Task CleanExitPersistence_SurvivesClientExitAndNewHeartbeatWithoutWatchdogRetry_AndManualRestoreOverrides()
    {
        var watcher = new FakeClientProcessWatcher();
        using var harness = new RecoveryHarness(processWatcher: watcher);
        await harness.Coordinator.InitializeAsync();

        var firstApp = Guid.NewGuid();
        await harness.HeartbeatAsync(firstApp, callerProcessId: 4242);

        await harness.Coordinator.RecordAsync(
            new IpcRecordPayload
            {
                ActionId = "mic.off",
                Mechanism = StateVocabulary.Mic,
                PriorState = StateVocabulary.Unmuted,
                RestoreRequired = true,
                PersistOnCleanExit = true,
                PersistOnReboot = false,
            },
            "test",
            CancellationToken.None);

        var watch = Assert.Single(watcher.CreatedWatches);

        // Clean exit skips mic restore and detaches the watch so normal process exit is ignored.
        var cleanReport = await harness.Coordinator.RestoreAllAsync(
            "clean-exit",
            RestoreTriggerKind.CleanExit,
            CancellationToken.None);
        Assert.Equal(0, cleanReport.RestoredCount);
        Assert.Equal(1, cleanReport.PersistedCount);
        Assert.Equal(0, cleanReport.ActionableRemainingCount);
        Assert.True(watch.IsDisposed);
        Assert.Empty(harness.Mic.Calls);

        watch.TriggerExit();
        harness.Clock.Advance(TimeSpan.FromMinutes(10));
        await harness.Coordinator.TickAsync();
        Assert.Empty(harness.Mic.Calls);

        // New app instance sees persisted family badge on heartbeat and still does not restore clean-exit entry.
        var secondApp = Guid.NewGuid();
        var heartbeat = await harness.HeartbeatAsync(secondApp, callerProcessId: 5252);
        Assert.Equal(1, heartbeat.PersistedCount);
        Assert.Equal(new[] { StateVocabulary.Mic }, heartbeat.PersistedFamilies);
        Assert.Empty(harness.Mic.Calls);

        // If the new live session crashes, PersistOnReboot=false means crash restore puts mic back on.
        var secondWatch = watcher.CreatedWatches[1];
        secondWatch.TriggerExit();
        await harness.Coordinator.TickAsync();
        Assert.Single(harness.Mic.Calls);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task RebootPersistence_KeepsEntryAcrossCrashAndBootGrace_UntilManualForceAll()
    {
        var watcher = new FakeClientProcessWatcher();
        using var harness = new RecoveryHarness(processWatcher: watcher);
        await harness.Coordinator.InitializeAsync();

        await harness.Coordinator.RecordAsync(
            new IpcRecordPayload
            {
                ActionId = "mic.off",
                Mechanism = StateVocabulary.Mic,
                PriorState = StateVocabulary.Unmuted,
                RestoreRequired = true,
                PersistOnCleanExit = true,
                PersistOnReboot = true,
            },
            "test",
            CancellationToken.None);

        await harness.HeartbeatAsync(Guid.NewGuid(), callerProcessId: 4242);
        Assert.Single(watcher.CreatedWatches).TriggerExit();
        harness.Clock.Advance(TimeSpan.FromMinutes(5));
        await harness.Coordinator.TickAsync();
        Assert.Empty(harness.Mic.Calls);

        var snap = harness.Coordinator.Snapshot();
        Assert.Equal(1, snap.PersistedCount);
        Assert.Equal(new[] { StateVocabulary.Mic }, snap.PersistedFamilies);

        var manual = await harness.Coordinator.RestoreAllAsync(
            "manual",
            RestoreTriggerKind.ManualForceAll,
            CancellationToken.None);
        Assert.True(manual.IsComplete);
        Assert.Single(harness.Mic.Calls);
        Assert.Equal(0, harness.Coordinator.Snapshot().PersistedCount);
    }

    [Fact]
    public async Task RunLoop_WhenIdle_ParksWithoutPollingUntilRecordWakesIt()
    {
        var clock = new TrackingClock();
        var restoredSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var directory = new StateTestDirectory();
        var logger = new RecordingLogger();
        var mic = new ScriptedMechanismRestorer(
            StateVocabulary.Mic,
            _ =>
            {
                restoredSignal.TrySetResult();
                return RestoreAttempt.Restored("unmuted");
            });
        var store = new StateStore(directory.StatePath, logger);
        var registry = new RestorerRegistry();
        registry.Register(mic);
        var engine = new RestoreEngine(store, registry, logger);
        var options = new RecoveryOptions
        {
            TimeProvider = clock,
            PollInterval = TimeSpan.FromMilliseconds(15),
        };
        using var coordinator = new RecoveryCoordinator(
            store,
            engine,
            logger,
            options,
            WindowsClientProcessWatcher.Instance);

        await coordinator.InitializeAsync();

        using var loopCts = new CancellationTokenSource();
        var runTask = coordinator.RunAsync(loopCts.Token);
        try
        {
            await Task.Delay(50);
            clock.Advance(TimeSpan.FromSeconds(30));
            await Task.Delay(30);

            Assert.Equal(0, clock.TimerCreationCount);
            Assert.Empty(mic.Calls);

            await coordinator.RecordAsync(
                new IpcRecordPayload
                {
                    ActionId = "mic.off",
                    Mechanism = StateVocabulary.Mic,
                    PriorState = StateVocabulary.Unmuted,
                    RestoreRequired = true,
                },
                "test",
                CancellationToken.None);
            await clock.FirstTimerCreated.Task.WaitAsync(TimeSpan.FromSeconds(2));

            clock.Advance(TimeSpan.FromMinutes(5));
            await restoredSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            loopCts.Cancel();
            await runTask;
        }

        Assert.Single(mic.Calls);
        Assert.Equal(0, coordinator.Snapshot().PendingCount);
    }

    private sealed class TrackingClock : TimeProvider
    {
        private DateTimeOffset utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private int timerCreationCount;

        public TaskCompletionSource FirstTimerCreated { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int TimerCreationCount => Volatile.Read(ref timerCreationCount);

        public override DateTimeOffset GetUtcNow() => utcNow;

        public void Advance(TimeSpan delta) => utcNow += delta;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (Interlocked.Increment(ref timerCreationCount) == 1)
            {
                FirstTimerCreated.TrySetResult();
            }

            return System.CreateTimer(callback, state, dueTime, period);
        }
    }
}
