using System.Text.Json;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Models;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Integration.Windows.State;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Service.Windows.State;
using Xunit;
using RecordingLogger = DeviceControl.Integration.Windows.State.RecordingLogger;

namespace DeviceControl.Integration.Windows.Recovery;

public sealed class RecoveryIpcTests
{
    private static IpcClient NewClient(RunningIpcServer server) =>
        new(
            new IpcClientOptions
            {
                PipeName = server.PipeName,
                ConnectTimeout = TimeSpan.FromSeconds(2),
                RequestTimeout = TimeSpan.FromSeconds(5),
                RequirePrivilegedServer = false,
            },
            new RecordingLogger());

    private static JsonElement Record(
        string mechanism = "mic",
        string priorState = "unmuted",
        bool restoreRequired = true,
        string actionId = "mic.off") =>
        JsonSerializer.SerializeToElement(
            new IpcRecordPayload
            {
                ActionId = actionId,
                Mechanism = mechanism,
                PriorState = priorState,
                RestoreRequired = restoreRequired,
            },
            IpcJson.Options);

    [Fact]
    public async Task Record_ThenRestore_RoundTripsThroughTheRouter()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);
        await using var client = NewClient(server);

        var recorded = await client.RequestAsync(IpcOperations.Record, Record(), CancellationToken.None);
        Assert.True(recorded.IsSuccess, recorded.FailureMessage);
        Assert.True(
            IpcPayload.TryRead(recorded.Response!.Payload, out IpcRecoveryStatePayload? state, out _));
        Assert.Equal(1, state!.PendingCount);
        Assert.True(state.RestorePending);

        var restored = await client.RequestAsync(IpcOperations.Restore, null, CancellationToken.None);
        Assert.True(restored.IsSuccess, restored.FailureMessage);
        Assert.True(
            IpcPayload.TryRead(restored.Response!.Payload, out IpcRestoreResultPayload? result, out _));
        Assert.Equal(1, result!.Restored);
        Assert.Equal(0, result.Remaining);
        Assert.Single(harness.Mic.Calls);
    }

    [Fact]
    public async Task Heartbeat_IsAnsweredWithTheCurrentSnapshot()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await harness.RecordMicAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);
        await using var client = NewClient(server);

        var payload = JsonSerializer.SerializeToElement(
            new IpcHeartbeatPayload { AppInstanceId = Guid.NewGuid() },
            IpcJson.Options);

        var response = await client.RequestAsync(IpcOperations.Heartbeat, payload, CancellationToken.None);

        Assert.True(response.IsSuccess, response.FailureMessage);
        Assert.True(
            IpcPayload.TryRead(response.Response!.Payload, out IpcRecoveryStatePayload? state, out _));
        Assert.Equal(1, state!.PendingCount);
        Assert.True(state.StateUsable);
    }

    [Fact]
    public async Task Record_WithAWrongMechanismKey_IsMalformedNotInternal()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);
        await using var client = NewClient(server);

        var response = await client.RequestAsync(
            IpcOperations.Record,
            Record(mechanism: "Mic"),
            CancellationToken.None);

        Assert.False(response.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, response.ServiceError!.Code);
        Assert.Empty((await harness.LoadAsync()).Document.Mechanisms);
    }

    [Fact]
    public async Task Heartbeat_WithoutAnAppInstanceId_IsMalformed()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);
        await using var client = NewClient(server);

        var response = await client.RequestAsync(
            IpcOperations.Heartbeat,
            JsonSerializer.SerializeToElement(new { }, IpcJson.Options),
            CancellationToken.None);

        Assert.False(response.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, response.ServiceError!.Code);
    }

    [Fact]
    public async Task RecoveryOperations_BeforeTheCoordinatorExists_AnswerUnavailable()
    {
        await using var server = await RunningIpcServer.StartAsync(recovery: () => null);
        await using var client = NewClient(server);

        var record = await client.RequestAsync(IpcOperations.Record, Record(), CancellationToken.None);
        Assert.False(record.IsSuccess);
        Assert.Equal(IpcErrorCode.Unavailable, record.ServiceError!.Code);

        var restore = await client.RequestAsync(IpcOperations.Restore, null, CancellationToken.None);
        Assert.False(restore.IsSuccess);
        Assert.Equal(IpcErrorCode.Unavailable, restore.ServiceError!.Code);

        Assert.Contains(
            server.Logger.Entries,
            entry => entry.Event == "ipc.request.unavailable");
    }

    [Fact]
    public async Task Heartbeat_PassesCallerProcessIdToRecoveryCoordinator()
    {
        var watcher = new FakeClientProcessWatcher();
        using var harness = new RecoveryHarness(processWatcher: watcher);
        await harness.Coordinator.InitializeAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);
        await using var client = NewClient(server);

        var payload = JsonSerializer.SerializeToElement(
            new IpcHeartbeatPayload { AppInstanceId = Guid.NewGuid() },
            IpcJson.Options);

        var response = await client.RequestAsync(IpcOperations.Heartbeat, payload, CancellationToken.None);

        Assert.True(response.IsSuccess, response.FailureMessage);
        var watch = Assert.Single(watcher.CreatedWatches);
        Assert.Equal((uint)Environment.ProcessId, watch.ProcessId);
    }

    [Fact]
    public async Task CleanExitRestoreMode_KeepsPersistedEntryOffAndReportsPersistedCount()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);
        await using var client = NewClient(server);

        var recordPayload = JsonSerializer.SerializeToElement(
            new IpcRecordPayload
            {
                ActionId = "mic.off",
                Mechanism = "mic",
                PriorState = "unmuted",
                RestoreRequired = true,
                PersistOnCleanExit = true,
                PersistOnReboot = false,
            },
            IpcJson.Options);

        var recorded = await client.RequestAsync(IpcOperations.Record, recordPayload, CancellationToken.None);
        Assert.True(recorded.IsSuccess, recorded.FailureMessage);

        var cleanExitPayload = JsonSerializer.SerializeToElement(
            new IpcRestorePayload { Mode = IpcRestoreMode.CleanExit },
            IpcJson.Options);
        var cleanExit = await client.RequestAsync(IpcOperations.Restore, cleanExitPayload, CancellationToken.None);
        Assert.True(cleanExit.IsSuccess, cleanExit.FailureMessage);
        Assert.True(
            IpcPayload.TryRead(cleanExit.Response!.Payload, out IpcRestoreResultPayload? cleanResult, out _));
        Assert.Equal(0, cleanResult!.Restored);
        Assert.Equal(1, cleanResult.Persisted);
        Assert.Equal(1, cleanResult.Remaining);
        Assert.Empty(harness.Mic.Calls);

        // Manual restore (null payload) overrides clean-exit persistence.
        var manual = await client.RequestAsync(IpcOperations.Restore, null, CancellationToken.None);
        Assert.True(manual.IsSuccess, manual.FailureMessage);
        Assert.True(
            IpcPayload.TryRead(manual.Response!.Payload, out IpcRestoreResultPayload? manualResult, out _));
        Assert.Equal(1, manualResult!.Restored);
        Assert.Equal(0, manualResult.Persisted);
        Assert.Equal(0, manualResult.Remaining);
        Assert.Single(harness.Mic.Calls);
    }

    [Fact]
    public async Task SyncPersistenceFromConfig_UpdatesStateAndClearsPersistedFamiliesWhenStayOffUnchecked()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);

        var persistCleanExit = true;
        var reporterOptions = new AppRecoveryOptions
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
        };

        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            reporterOptions,
            persistenceProvider: () => new ConfigPersistence
            {
                Mic = new ConfigFamilyPersistence { StayOffOnCleanExit = persistCleanExit },
            });

        reporter.Start();
        reporter.OnCompleted(new ActionCompleted
        {
            Timestamp = DateTimeOffset.UtcNow,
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
                        ItemId = "ep",
                        Status = ActionStatus.Ok,
                        PriorState = "unmuted",
                        VerifiedState = "muted",
                    },
                ],
            },
        });

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!reporter.PersistedFamilies.Contains("mic", StringComparer.OrdinalIgnoreCase))
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for persisted mic family.");
            await Task.Delay(20);
        }

        persistCleanExit = false;
        reporter.SyncPersistenceFromConfig();

        deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (reporter.PersistedFamilies.Count > 0)
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for persisted families to clear.");
            await Task.Delay(20);
        }

        var loaded = await harness.Store.LoadAsync(CancellationToken.None);
        Assert.NotNull(loaded.Document);
        var entry = Assert.Single(loaded.Document!.Mechanisms);
        Assert.Equal("mic", entry.Mechanism);
        Assert.False(entry.PersistOnCleanExit);
    }

    [Fact]
    public async Task SyncPersistenceFromConfig_UpdatesAllFamiliesIncludingCameraAndWifiAndClearsPersistedFamilies()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();
        await harness.Coordinator.RecordDevicesAsync(
            disabled:
            [
                new StateDeviceEntry
                {
                    InstanceId = @"USB\VID_046D&PID_085E\7&2b0f8a1c&0&0000",
                    DeviceClass = StateVocabulary.Camera,
                    PriorEnabled = true,
                    ActionId = "camera.off",
                    PersistOnCleanExit = true,
                    PersistOnReboot = true,
                },
                new StateDeviceEntry
                {
                    InstanceId = @"PCI\VEN_14C3&DEV_7961\4&75A1E93&0&0011",
                    DeviceClass = StateVocabulary.Wifi,
                    PriorEnabled = true,
                    ActionId = "wifi.off",
                    PersistOnCleanExit = true,
                    PersistOnReboot = false,
                },
            ],
            reenabled: [],
            caller: "test",
            CancellationToken.None);

        await using var server = await RunningIpcServer.StartAsync(
            recovery: () => harness.Coordinator);

        var persistCameraCleanExit = true;
        var persistWifiCleanExit = true;
        var reporterOptions = new AppRecoveryOptions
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
        };

        await using var reporter = new AppRecoveryReporter(
            new RecordingLogger(),
            reporterOptions,
            persistenceProvider: () => new ConfigPersistence
            {
                Camera = new ConfigFamilyPersistence
                {
                    StayOffOnCleanExit = persistCameraCleanExit,
                    StayOffAfterCrashOrReboot = true,
                },
                Wifi = new ConfigFamilyPersistence
                {
                    StayOffOnCleanExit = persistWifiCleanExit,
                    StayOffAfterCrashOrReboot = false,
                },
            });

        reporter.Start();

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!reporter.PersistedFamilies.Contains("camera", StringComparer.OrdinalIgnoreCase)
            || !reporter.PersistedFamilies.Contains("wifi", StringComparer.OrdinalIgnoreCase))
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for persisted camera and wifi families.");
            await Task.Delay(20);
        }

        persistCameraCleanExit = false;
        persistWifiCleanExit = false;
        reporter.SyncPersistenceFromConfig();

        deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (reporter.PersistedFamilies.Contains("wifi", StringComparer.OrdinalIgnoreCase))
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for wifi persisted badge to clear.");
            await Task.Delay(20);
        }

        var loaded = await harness.Store.LoadAsync(CancellationToken.None);
        Assert.NotNull(loaded.Document);
        var cameraEntry = Assert.Single(loaded.Document!.Devices, d => d.DeviceClass == StateVocabulary.Camera);
        var wifiEntry = Assert.Single(loaded.Document.Devices, d => d.DeviceClass == StateVocabulary.Wifi);
        Assert.False(cameraEntry.PersistOnCleanExit);
        Assert.True(cameraEntry.PersistOnReboot);
        Assert.False(wifiEntry.PersistOnCleanExit);
        Assert.False(wifiEntry.PersistOnReboot);
    }
}
