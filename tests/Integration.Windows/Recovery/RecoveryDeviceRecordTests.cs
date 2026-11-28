using DeviceControl.Integration.Windows.State;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Service.Windows.State;
using Xunit;

namespace DeviceControl.Integration.Windows.Recovery;

/// <summary>
/// How a privileged action's device changes reach the state file: the disabled device is
/// recorded so a later restore can enable it, and an enable clears the record.
/// </summary>
public sealed class RecoveryDeviceRecordTests
{
    private const string CameraA = @"USB\VID_0001&PID_0001\A";
    private const string CameraB = @"USB\VID_0001&PID_0001\B";

    private static StateDeviceEntry Entry(string instanceId = CameraA) =>
        new()
        {
            InstanceId = instanceId,
            DeviceClass = StateVocabulary.Camera,
            PriorEnabled = true,
            ActionId = "camera.off",
        };

    [Fact]
    public async Task ARecordedDisable_ReachesTheStateFile()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        var result = await harness.Coordinator.RecordDevicesAsync(
            new[] { Entry() },
            Array.Empty<string>(),
            "test",
            CancellationToken.None);

        Assert.True(result.Succeeded);

        var document = (await harness.LoadAsync()).Document;
        var entry = Assert.Single(document.Devices);
        Assert.Equal(CameraA, entry.InstanceId);
        Assert.Equal(StateVocabulary.Camera, entry.DeviceClass);
        Assert.True(entry.PriorEnabled);
        Assert.Equal("camera.off", entry.ActionId);
        Assert.Equal(1, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task AnEnable_ClearsTheMatchingRecord()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await harness.Coordinator.RecordDevicesAsync(
            new[] { Entry() },
            Array.Empty<string>(),
            "test",
            CancellationToken.None);

        await harness.Coordinator.RecordDevicesAsync(
            Array.Empty<StateDeviceEntry>(),
            new[] { CameraA },
            "test",
            CancellationToken.None);

        Assert.Empty((await harness.LoadAsync()).Document.Devices);
        Assert.Equal(0, harness.Coordinator.Snapshot().PendingCount);
    }

    [Fact]
    public async Task ARedisabledDevice_ReplacesItsRecordInsteadOfDuplicatingIt()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await harness.Coordinator.RecordDevicesAsync(
            new[] { Entry() },
            Array.Empty<string>(),
            "test",
            CancellationToken.None);

        await harness.Coordinator.RecordDevicesAsync(
            new[] { Entry() with { ActionId = "camera.toggle" } },
            Array.Empty<string>(),
            "test",
            CancellationToken.None);

        var entry = Assert.Single((await harness.LoadAsync()).Document.Devices);
        Assert.Equal("camera.toggle", entry.ActionId);
    }

    [Fact]
    public async Task TheRecordNamesTheLiveAppInstance()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        var app = Guid.NewGuid();
        await harness.HeartbeatAsync(app);

        await harness.Coordinator.RecordDevicesAsync(
            new[] { Entry() },
            Array.Empty<string>(),
            "test",
            CancellationToken.None);

        Assert.Equal(app, (await harness.LoadAsync()).Document.AppInstanceId);
    }

    [Fact]
    public async Task ADisabledEntryWithAPriorDisabledState_IsRefusedAsAnInvalidRequest()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        var result = await harness.Coordinator.RecordDevicesAsync(
            new[] { Entry() with { PriorEnabled = false } },
            Array.Empty<string>(),
            "test",
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.True(result.InvalidRequest);
        Assert.Empty((await harness.LoadAsync()).Document.Devices);
    }

    [Fact]
    public async Task TheSameDeviceInBothDirections_IsRefused()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        var result = await harness.Coordinator.RecordDevicesAsync(
            new[] { Entry() },
            new[] { CameraA },
            "test",
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.True(result.InvalidRequest);
    }

    [Fact]
    public async Task ADisabledDeviceWithoutAnInstanceId_IsRefused()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        var result = await harness.Coordinator.RecordDevicesAsync(
            new[] { Entry(instanceId: " ") },
            Array.Empty<string>(),
            "test",
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.True(result.InvalidRequest);
    }

    [Fact]
    public async Task ARecordedCamera_IsRestoredByTheCameraRestorerAndDropped()
    {
        using var harness = new RecoveryHarness();
        await harness.Coordinator.InitializeAsync();

        await harness.Coordinator.RecordDevicesAsync(
            new[] { Entry(), Entry(CameraB) },
            Array.Empty<string>(),
            "test",
            CancellationToken.None);

        var camera = new ScriptedDeviceRestorer(
            StateVocabulary.Camera,
            _ => RestoreAttempt.Restored("enabled"));

        var registry = new RestorerRegistry();
        registry.Register(camera);

        var engine = new RestoreEngine(harness.Store, registry, harness.Logger);
        var report = await engine.RestoreAllAsync();

        Assert.Equal(2, camera.Calls.Count);
        Assert.All(report.Outcomes, outcome => Assert.Equal(RestoreAttemptKind.Restored, outcome.Kind));
        Assert.Empty((await harness.LoadAsync()).Document.Devices);
    }
}
