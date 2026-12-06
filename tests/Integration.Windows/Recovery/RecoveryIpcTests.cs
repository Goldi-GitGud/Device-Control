using System.Text.Json;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Ipc;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Integration.Windows.State;
using DeviceControl.Service.Windows.Recovery;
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
}
