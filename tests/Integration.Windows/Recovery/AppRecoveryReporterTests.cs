using System.IO.Pipes;
using System.Text.Json;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Models;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Integration.Windows.State;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Core.State;
using Xunit;
using RecordingLogger = DeviceControl.Integration.Windows.State.RecordingLogger;

namespace DeviceControl.Integration.Windows.Recovery;

public sealed class AppRecoveryReporterTests
{
    private static AppRecoveryOptions Options(string pipeName) =>
        new()
        {
            HeartbeatInterval = TimeSpan.FromMilliseconds(50),
            RecordRetryInterval = TimeSpan.FromMilliseconds(20),
            MaxRecordRetryInterval = TimeSpan.FromMilliseconds(100),
            ClientOptions = new IpcClientOptions
            {
                PipeName = pipeName,
                ConnectTimeout = TimeSpan.FromSeconds(2),
                RequestTimeout = TimeSpan.FromSeconds(5),
                InitialReconnectDelay = TimeSpan.FromMilliseconds(10),
                MaxReconnectDelay = TimeSpan.FromMilliseconds(50),
                RequirePrivilegedServer = false,
            },
        };

    private static async Task WaitUntilAsync(Func<bool> condition, string message)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail(message);
            }

            await Task.Delay(20);
        }
    }

    private static ActionCompleted Muted() =>
        new()
        {
            Timestamp = DateTimeOffset.UnixEpoch,
            ActionId = "mic.off",
            DeviceKey = "mic",
            Trigger = "hotkey",
            Layer = ActionLayer.UserSession,
            Duration = TimeSpan.Zero,
            Result = new ActionResult
            {
                ActionId = "mic.off",
                DeviceKey = "mic",
                Layer = ActionLayer.UserSession,
                Status = ActionStatus.Ok,
                Mechanism = "endpoint-mute",
                Duration = TimeSpan.Zero,
                Items =
                [
                    new ActionItemResult
                    {
                        ItemId = "endpoint",
                        Status = ActionStatus.Ok,
                        PriorState = "unmuted",
                        VerifiedState = "muted",
                    },
                ],
            },
        };

    private static ActionCompleted Unmuted() =>
        Muted() with
        {
            ActionId = "mic.on",
            Result = Muted().Result with
            {
                ActionId = "mic.on",
                Items =
                [
                    new ActionItemResult
                    {
                        ItemId = "endpoint",
                        Status = ActionStatus.Ok,
                        PriorState = "muted",
                        VerifiedState = "unmuted",
                    },
                ],
            },
        };

    private static ActionCompleted BluetoothOff() =>
        new()
        {
            Timestamp = DateTimeOffset.UnixEpoch,
            ActionId = "bluetooth.off",
            DeviceKey = "bluetooth",
            Trigger = "hotkey",
            Layer = ActionLayer.L2Device,
            Duration = TimeSpan.Zero,
            Result = new ActionResult
            {
                ActionId = "bluetooth.off",
                DeviceKey = "bluetooth",
                Layer = ActionLayer.L2Device,
                Status = ActionStatus.Ok,
                Mechanism = "radio-state",
                Duration = TimeSpan.Zero,
                Items =
                [
                    new ActionItemResult
                    {
                        ItemId = "Bluetooth",
                        Status = ActionStatus.Ok,
                        PriorState = "on",
                        VerifiedState = "off",
                    },
                ],
            },
        };

    private static ActionCompleted BluetoothAlreadyOff() =>
        BluetoothOff() with
        {
            Result = BluetoothOff().Result with
            {
                Items =
                [
                    new ActionItemResult
                    {
                        ItemId = "Bluetooth",
                        Status = ActionStatus.Ok,
                        PriorState = "off",
                        VerifiedState = "off",
                    },
                ],
            },
        };

    private static ActionCompleted BluetoothOn() =>
        BluetoothOff() with
        {
            ActionId = "bluetooth.on",
            Result = BluetoothOff().Result with
            {
                ActionId = "bluetooth.on",
                Items =
                [
                    new ActionItemResult
                    {
                        ItemId = "Bluetooth",
                        Status = ActionStatus.Ok,
                        PriorState = "off",
                        VerifiedState = "on",
                    },
                ],
            },
        };

    [Fact]
    public async Task TheReporterRecordsTheRadioCutAndForgetsItWhenTurnedBackOn()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        var pipeName = "DeviceControl.test." + Guid.NewGuid().ToString("N");

        await using var reporter = new AppRecoveryReporter(new RecordingLogger(), Options(pipeName));
        reporter.Start();

        await using var server = await RunningIpcServer.StartAsync(
            pipeName: pipeName,
            recovery: () => harness.Coordinator);

        reporter.OnCompleted(BluetoothOff());

        await WaitUntilAsync(
            () => harness.Coordinator.Snapshot().PendingCount == 1,
            "the service never recorded the radio cut");

        var load = await harness.Store.LoadAsync();
        var entry = Assert.Single(load.Document.Mechanisms);
        Assert.Equal(StateVocabulary.Bluetooth, entry.Mechanism);
        Assert.Equal(StateVocabulary.On, entry.PriorState);
        Assert.Equal("bluetooth.off", entry.ActionId);
        Assert.True(reporter.HasLocalChange(AppRecoveryReporter.BluetoothMechanism));

        reporter.OnCompleted(BluetoothOn());

        await WaitUntilAsync(
            () => harness.Coordinator.Snapshot().PendingCount == 0,
            "the radio record was never forgotten after the app turned it back on");

        Assert.False(reporter.HasLocalChange(AppRecoveryReporter.BluetoothMechanism));
    }

    [Fact]
    public async Task TheReporterDoesNotRecordARepeatRadioOff()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        var pipeName = "DeviceControl.test." + Guid.NewGuid().ToString("N");

        await using var reporter = new AppRecoveryReporter(new RecordingLogger(), Options(pipeName));
        reporter.OnCompleted(BluetoothAlreadyOff());

        Assert.False(reporter.HasLocalChange(AppRecoveryReporter.BluetoothMechanism));
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task TheReporterRestoresTheRadioLocallyWhenTheServiceIsGone()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        var pipeName = "DeviceControl.test." + Guid.NewGuid().ToString("N");
        var undone = new List<string>();

        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            Options(pipeName),
            localUndo: mechanism =>
            {
                undone.Add(mechanism);
                return true;
            });

        reporter.Start();
        reporter.OnCompleted(BluetoothOff());

        await using (var first = await RunningIpcServer.StartAsync(
            pipeName: pipeName,
            recovery: () => harness.Coordinator))
        {
            await WaitUntilAsync(
                () => harness.Coordinator.Snapshot().PendingCount == 1,
                "the service never recorded the radio cut");
        }

        using (var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            var outcome = await reporter.RestoreAllAsync(budget.Token);

            Assert.False(outcome.Answered, outcome.Describe());
            Assert.Contains("bluetooth", outcome.Message);
        }

        Assert.Equal(new[] { "bluetooth" }, undone);
        Assert.False(reporter.HasLocalChange(AppRecoveryReporter.BluetoothMechanism));

        await using var second = await RunningIpcServer.StartAsync(
            pipeName: pipeName,
            recovery: () => harness.Coordinator);

        await WaitUntilAsync(
            () => harness.Coordinator.Snapshot().PendingCount == 0,
            "the forget queued by the local undo was never delivered");
    }

    [Fact]
    public async Task TheReporterRecordsTheCutAndTheServiceRestoresIt()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);

        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            Options(server.PipeName));
        reporter.Start();
        reporter.OnCompleted(Muted());

        Assert.True(reporter.HasLocalChange("mic"));

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = await reporter.RestoreAllAsync(budget.Token);

        Assert.True(outcome.CompletedFully, outcome.Describe());
        Assert.Equal(1, outcome.Restored);
        Assert.Single(harness.Mic.Calls);
        Assert.False(reporter.HasLocalChange("mic"));
    }

    [Fact]
    public async Task TheReporterForgetsTheRecordWhenTheAppUndidTheChangeItself()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);

        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            Options(server.PipeName));
        reporter.Start();
        reporter.OnCompleted(Muted());
        reporter.OnCompleted(Unmuted());

        Assert.False(reporter.HasLocalChange("mic"));

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = await reporter.RestoreAllAsync(budget.Token);

        Assert.True(outcome.CompletedFully, outcome.Describe());
        Assert.Empty(harness.Mic.Calls);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task TheReporterUndoesLocallyAndQueuesAForgetWhenTheServiceIsGone()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        var pipeName = "DeviceControl.test." + Guid.NewGuid().ToString("N");
        var undos = 0;

        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            Options(pipeName),
            localUndo: _ =>
            {
                undos++;
                return true;
            });

        reporter.Start();
        reporter.OnCompleted(Muted());

        await using (var first = await RunningIpcServer.StartAsync(
            pipeName: pipeName,
            recovery: () => harness.Coordinator))
        {
            await WaitUntilAsync(
                () => harness.Coordinator.Snapshot().PendingCount == 1,
                "the service never recorded the cut");
        }

        using (var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            var outcome = await reporter.RestoreAllAsync(budget.Token);

            Assert.False(outcome.Answered, outcome.Describe());
            Assert.Contains("unmuted locally", outcome.Message);
        }

        Assert.Equal(1, undos);
        Assert.False(reporter.HasLocalChange("mic"));

        // The service comes back: the queued forget must be delivered before anything restores,
        // so the record that the local undo already handled can never put the mute back.
        await using var second = await RunningIpcServer.StartAsync(
            pipeName: pipeName,
            recovery: () => harness.Coordinator);

        await WaitUntilAsync(
            () => harness.Coordinator.Snapshot().PendingCount == 0,
            "the forget queued by the local undo was never delivered");

        Assert.Empty(harness.Mic.Calls);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task TheReporterDoesNotUndoLocallyWhenTheServiceAnswered()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        harness.AnswerMic(_ => RestoreAttempt.Failed("the endpoint refused the change"));

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);

        var undos = 0;
        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            Options(server.PipeName),
            localUndo: _ =>
            {
                undos++;
                return true;
            });

        reporter.Start();
        reporter.OnCompleted(Muted());

        await WaitUntilAsync(
            () => harness.Coordinator.Snapshot().PendingCount == 1,
            "the service never recorded the cut");

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = await reporter.RestoreAllAsync(budget.Token);

        Assert.True(outcome.Answered, outcome.Describe());
        Assert.False(outcome.CompletedFully);
        Assert.Equal(1, outcome.Failed);
        Assert.Equal(0, undos);
        Assert.True(reporter.HasLocalChange("mic"));
        Assert.Equal(1, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task TheRestoreCommandUsesTheSameRequestAndReportsTheCounts()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = await RestoreCommand.RunAsync(
            new IpcClientOptions
            {
                PipeName = server.PipeName,
                ConnectTimeout = TimeSpan.FromSeconds(2),
                RequestTimeout = TimeSpan.FromSeconds(5),
                RequirePrivilegedServer = false,
            },
            budget.Token);

        Assert.True(outcome.Answered, outcome.Describe());
        Assert.True(outcome.CompletedFully, outcome.Describe());
        Assert.Equal(1, outcome.Restored);
        Assert.Single(harness.Mic.Calls);
    }

    [Fact]
    public async Task Restore_GetsItsOwnBudgetInsteadOfTheGeneralRequestTimeout()
    {
        using var harness = new RecoveryHarness(_ =>
        {
            using var delay = new ManualResetEventSlim(false);
            delay.Wait(350);
            return RestoreAttempt.Restored("unmuted");
        });
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator,
            requestTimeout: TimeSpan.FromMilliseconds(200),
            restoreTimeout: TimeSpan.FromSeconds(5));

        var outcome = await RestoreCommand.RunAsync(
            new IpcClientOptions
            {
                PipeName = server.PipeName,
                ConnectTimeout = TimeSpan.FromSeconds(2),
                RequestTimeout = TimeSpan.FromMilliseconds(200),
                RestoreRequestTimeout = TimeSpan.FromSeconds(5),
                RequirePrivilegedServer = false,
            },
            CancellationToken.None);

        Assert.True(outcome.CompletedFully, outcome.Describe());
        Assert.Equal(1, outcome.Restored);
        Assert.Single(harness.Mic.Calls);
    }

    [Fact]
    public async Task TheRestoreCommandReportsAnUnreachableService()
    {
        var outcome = await RestoreCommand.RunAsync(
            new IpcClientOptions
            {
                PipeName = "DeviceControl.test.absent." + Guid.NewGuid().ToString("N"),
                ConnectTimeout = TimeSpan.FromMilliseconds(100),
                RequestTimeout = TimeSpan.FromMilliseconds(100),
            },
            CancellationToken.None);

        Assert.False(outcome.Answered);
        Assert.False(outcome.CompletedFully);
        Assert.NotNull(outcome.Message);
    }

    [Fact]
    public async Task ARecordThatRacesTheFirstHeartbeat_IsNotStampedWithThePreviousInstance()
    {
        using var harness = new RecoveryHarness();

        // The predecessor crashed with a record and its instance id still in the file.
        await harness.Store.SaveAsync(StateTestDirectory.Document(
            new StateMechanismEntry
            {
                Mechanism = StateVocabulary.Bluetooth,
                PriorState = StateVocabulary.On,
                ActionId = "bluetooth.off",
            }));
        await harness.Coordinator.InitializeAsync();

        var pipeName = "DeviceControl.test." + Guid.NewGuid().ToString("N");
        var options = new AppRecoveryOptions
        {
            // Long enough that the old code - which sent the record without waiting for a
            // heartbeat - would clearly lose the race and be restored by the next heartbeat.
            HeartbeatInterval = TimeSpan.FromSeconds(3),
            RecordRetryInterval = TimeSpan.FromMilliseconds(20),
            MaxRecordRetryInterval = TimeSpan.FromMilliseconds(50),
            ClientOptions = new IpcClientOptions
            {
                PipeName = pipeName,
                ConnectTimeout = TimeSpan.FromMilliseconds(200),
                RequestTimeout = TimeSpan.FromSeconds(1),
                InitialReconnectDelay = TimeSpan.FromMilliseconds(20),
                MaxReconnectDelay = TimeSpan.FromMilliseconds(50),
                RequirePrivilegedServer = false,
            },
        };

        await using var reporter = new AppRecoveryReporter(new RecordingLogger(), options);

        // No service yet: the first heartbeat fails, and the queued record must not be flushed.
        reporter.Start();
        reporter.OnCompleted(Muted());

        await Task.Delay(150);

        await using var server = await RunningIpcServer.StartAsync(
            pipeName: pipeName,
            recovery: () => harness.Coordinator);

        await WaitUntilAsync(
            () => harness.Coordinator.Snapshot().PendingCount >= 2,
            "the service never recorded the live cut");

        // The next heartbeat of this same session must not look like a new instance.
        await Task.Delay(TimeSpan.FromSeconds(4));

        var load = await harness.LoadAsync();
        Assert.Contains(load.Document.Mechanisms, entry => entry.Mechanism == StateVocabulary.Mic);
        Assert.Empty(harness.Mic.Calls);
    }

    [Fact]
    public async Task AServiceSideRestoreWhileTheAppIsAlive_ClearsTheLocalClaim()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);

        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            Options(server.PipeName));

        reporter.Start();
        reporter.OnCompleted(Muted());

        await WaitUntilAsync(
            () => harness.Coordinator.Snapshot().PendingCount == 1,
            "the service never recorded the cut");

        await harness.Coordinator.RestoreAllAsync("watchdog-timeout", CancellationToken.None);

        await WaitUntilAsync(
            () => !reporter.HasLocalChange("mic"),
            "the app kept claiming a local cut that the service had already restored");

        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
        Assert.Single(harness.Mic.Calls);
    }

    [Fact]
    public async Task CleanExitWithAnExpiredBudget_StillUndoesTheLocalChange()
    {
        var undos = 0;
        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            Options("DeviceControl.test.unused." + Guid.NewGuid().ToString("N")),
            localUndo: _ =>
            {
                undos++;
                return true;
            });

        reporter.OnCompleted(Muted());

        using var expired = new CancellationTokenSource();
        expired.Cancel();

        var outcome = await reporter.RestoreAndStopAsync(expired.Token);

        Assert.Equal(1, undos);
        Assert.False(reporter.HasLocalChange("mic"));
        Assert.False(outcome.Answered);
        Assert.Contains("unmuted locally", outcome.Message);
    }

    [Fact]
    public async Task PendingIsLoggedOncePerEpisodeNotOncePerHeartbeat()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);

        var logger = new RecordingLogger();
        await using var reporter = new AppRecoveryReporter(logger, Options(server.PipeName));

        reporter.Start();
        reporter.OnCompleted(Muted());

        await WaitUntilAsync(
            () => logger.Entries.Count(entry => entry.Event == "recovery.pending") == 1,
            "the pending episode was never logged");

        // Several more heartbeats report the same count; none of them may log again.
        await Task.Delay(TimeSpan.FromMilliseconds(400));
        Assert.Equal(1, logger.Entries.Count(entry => entry.Event == "recovery.pending"));

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = await reporter.RestoreAllAsync(budget.Token);
        Assert.True(outcome.CompletedFully, outcome.Describe());

        // Let at least one heartbeat observe the now-empty state, so the next cut is a new
        // episode rather than a continuation of the one already reported.
        await WaitUntilAsync(
            () => harness.Coordinator.Snapshot().PendingCount == 0,
            "the service never cleared the pending state");
        await Task.Delay(TimeSpan.FromMilliseconds(500));

        reporter.OnCompleted(Muted());

        await WaitUntilAsync(
            () => logger.Entries.Count(entry => entry.Event == "recovery.pending") == 2,
            "a second pending episode was never logged");
    }

    [Fact]
    public async Task AServiceSideRestoreWhileTheAppIsAlive_RaisesServiceReconciledWithClearedMechanisms()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);

        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            Options(server.PipeName));

        IReadOnlyList<string>? reconciledMechanisms = null;
        reporter.ServiceReconciled += cleared => reconciledMechanisms = cleared;

        reporter.Start();
        reporter.OnCompleted(Muted());

        await WaitUntilAsync(
            () => harness.Coordinator.Snapshot().PendingCount == 1,
            "the service never recorded the cut");

        await harness.Coordinator.RestoreAllAsync("watchdog-timeout", CancellationToken.None);

        await WaitUntilAsync(
            () => reconciledMechanisms is not null,
            "ServiceReconciled was never raised after service-side restore");

        Assert.Equal([AppRecoveryReporter.MicMechanism], reconciledMechanisms!);
    }

    [Fact]
    public async Task CleanExit_WhenRecordFailedToFlushBeforeServiceAnsweredZero_StillUndoesLocally()
    {
        var pipeName = "DeviceControl.test." + Guid.NewGuid().ToString("N");
        using var serverCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = RunScriptedCleanExitPipeAsync(pipeName, serverCts.Token);

        var undos = 0;
        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            Options(pipeName),
            localUndo: _ =>
            {
                undos++;
                return true;
            });

        reporter.Start();
        reporter.OnCompleted(Muted());
        await Task.Delay(120);

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var outcome = await reporter.RestoreAndStopAsync(budget.Token);

        await serverCts.CancelAsync();
        await serverTask;

        Assert.Equal(1, undos);
        Assert.False(reporter.HasLocalChange(AppRecoveryReporter.MicMechanism));
        Assert.True(outcome.Answered);
        Assert.Equal(1, outcome.Restored);
        Assert.Contains("unmuted locally", outcome.Message);
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 1)]
    [InlineData(false, true, 0)]
    public async Task CleanExit_WhenServiceFailsOrSkipsLocalMechanism_FallsBackToLocalUndoUnlessPersisted(
        bool skipInsteadOfFail,
        bool stayOffOnCleanExit,
        int expectedUndos)
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        harness.AnswerMic(_ => skipInsteadOfFail
            ? RestoreAttempt.Skipped(MicMechanismRestorer.NoActiveEndpoint, keepEntry: false)
            : RestoreAttempt.Failed("session 0 could not access user capture endpoint"));

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);

        var undos = 0;
        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            Options(server.PipeName),
            localUndo: _ =>
            {
                undos++;
                return true;
            },
            persistenceProvider: () => new ConfigPersistence
            {
                Mic = new ConfigFamilyPersistence { StayOffOnCleanExit = stayOffOnCleanExit },
            });

        reporter.Start();
        reporter.OnCompleted(Muted());

        await WaitUntilAsync(
            () => harness.Coordinator.Snapshot().PendingCount == 1,
            "the service never recorded the cut");

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = await reporter.RestoreAndStopAsync(budget.Token);

        Assert.Equal(expectedUndos, undos);
        if (expectedUndos > 0)
        {
            Assert.False(reporter.HasLocalChange(AppRecoveryReporter.MicMechanism));
            Assert.Contains("unmuted locally", outcome.Message);
            Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
        }
        else
        {
            Assert.Equal(1, outcome.Persisted);
            Assert.Equal(1, harness.Coordinator.Snapshot().PendingCount);
        }
    }

    [Fact]
    public async Task CleanExit_BypassesReconnectBackoffAfterTransientFailure()
    {
        var pipeName = "DeviceControl.test." + Guid.NewGuid().ToString("N");
        var options = new AppRecoveryOptions
        {
            HeartbeatInterval = TimeSpan.FromSeconds(30),
            RecordRetryInterval = TimeSpan.FromSeconds(30),
            MaxRecordRetryInterval = TimeSpan.FromSeconds(30),
            ClientOptions = new IpcClientOptions
            {
                PipeName = pipeName,
                ConnectTimeout = TimeSpan.FromMilliseconds(50),
                RequestTimeout = TimeSpan.FromSeconds(5),
                InitialReconnectDelay = TimeSpan.FromSeconds(30),
                MaxReconnectDelay = TimeSpan.FromSeconds(30),
                RequirePrivilegedServer = false,
            },
        };

        var clock = new TestClock();
        var logger = new RecordingLogger();
        var client = new IpcClient(options.ClientOptions, logger, clock);

        // Drive IpcClient into its 30s reconnect backoff window.
        var initialFailure = await client.StatusAsync(CancellationToken.None);
        Assert.False(initialFailure.IsAnswered);
        Assert.True(client.NextAttemptUtc > clock.GetUtcNow() + TimeSpan.FromSeconds(20));

        await using var reporter = new AppRecoveryReporter(
            logger,
            options,
            client: client);
        reporter.Start();

        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await harness.HeartbeatAsync(reporter.AppInstanceId);
        await harness.RecordMicAsync();

        await using var server = await RunningIpcServer.StartAsync(
            pipeName: pipeName,
            recovery: () => harness.Coordinator);

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var outcome = await reporter.RestoreAndStopAsync(budget.Token);

        Assert.True(outcome.Answered, outcome.Describe());
        Assert.True(outcome.CompletedFully, outcome.Describe());
        Assert.Equal(1, outcome.Restored);
        Assert.Single(harness.Mic.Calls);
    }

    [Fact]
    public void RecoveryRestoreOutcome_Describe_ReportsNonPersistedSkippedEvenWhenRemainingIsZero()
    {
        var outcome = RecoveryRestoreOutcome.FromCounts(
            restored: 0,
            skipped: 1,
            failed: 0,
            remaining: 0,
            refusal: null,
            persisted: 0);

        var description = outcome.Describe();
        Assert.Contains("skipped 1", description, StringComparison.Ordinal);
        Assert.DoesNotContain("nothing is left to restore", description, StringComparison.Ordinal);
    }

    private static async Task RunScriptedCleanExitPipeAsync(string pipeName, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var server = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            try
            {
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            while (!cancellationToken.IsCancellationRequested && server.IsConnected)
            {
                var read = await IpcStreamFraming.ReadAsync(server, cancellationToken).ConfigureAwait(false);
                if (read.IsEndOfStream || read.IsFatal)
                {
                    break;
                }

                var request = read.Decoded!.Envelope!;
                IpcEnvelope response = request.Operation switch
                {
                    IpcOperations.Heartbeat => IpcMessages.Success(
                        request,
                        JsonSerializer.SerializeToElement(
                            new IpcRecoveryStatePayload
                            {
                                RestorePending = false,
                                PendingCount = 0,
                                StateUsable = true,
                            },
                            IpcJson.Options)),
                    IpcOperations.Record => IpcMessages.Failure(
                        request,
                        IpcErrorCode.Unavailable,
                        "disk write refused"),
                    IpcOperations.Restore => IpcMessages.Success(
                        request,
                        JsonSerializer.SerializeToElement(
                            new IpcRestoreResultPayload
                            {
                                Restored = 0,
                                Skipped = 0,
                                Failed = 0,
                                Remaining = 0,
                                StateWritten = true,
                            },
                            IpcJson.Options)),
                    _ => IpcMessages.Failure(request, IpcErrorCode.UnknownOperation, "unsupported"),
                };

                await IpcStreamFraming.WriteAsync(server, response, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
