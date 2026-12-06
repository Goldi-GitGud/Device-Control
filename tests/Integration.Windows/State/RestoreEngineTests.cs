using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Service.Windows.State;
using Xunit;

namespace DeviceControl.Integration.Windows.State;

public sealed class RestoreEngineTests
{
    private const string AppId = "9f1c2b7e-4a55-4c2e-9a1f-6d3f0c2b8e11";
    private const string Timestamp = "2026-10-31T09:12:44.1234567+00:00";

    private static StateDeviceEntry Camera(string instanceId = @"USB\VID_046D&PID_085E\7&2b0f8a1c&0&0000") =>
        new()
        {
            InstanceId = instanceId,
            DeviceClass = StateVocabulary.Camera,
            PriorEnabled = true,
            ActionId = "camera.off",
        };

    private static StateMechanismEntry Mechanism(string mechanism, string priorState) =>
        new() { Mechanism = mechanism, PriorState = priorState };

    private static (RestoreEngine Engine, StateStore Store, RecordingLogger Logger) Create(
        StateTestDirectory directory,
        RestorerRegistry restorers)
    {
        var logger = new RecordingLogger();
        var store = new StateStore(directory.StatePath, logger);
        return (new RestoreEngine(store, restorers, logger), store, logger);
    }

    [Fact]
    public async Task NothingToRestore_IsACompletedNoOp()
    {
        using var directory = new StateTestDirectory();
        var (engine, _, logger) = Create(directory, RestorerRegistry.CreateDefault());

        var report = await engine.RestoreAllAsync();

        Assert.True(report.IsComplete);
        Assert.Empty(report.Outcomes);
        Assert.Equal(0, report.RemainingCount);
        Assert.False(File.Exists(directory.StatePath));
        Assert.Contains(logger.Entries, entry => entry.Event == "restore.nothing");
    }

    [Fact]
    public async Task EverythingResolved_DeletesTheStateFile()
    {
        using var directory = new StateTestDirectory();
        var registry = new RestorerRegistry();
        registry.Register(new ScriptedDeviceRestorer(
            StateVocabulary.Camera,
            _ => RestoreAttempt.Restored("enabled and read back")));
        registry.Register(new ScriptedMechanismRestorer(
            StateVocabulary.Mic,
            _ => RestoreAttempt.Restored("unmuted")));
        var (engine, store, _) = Create(directory, registry);

        await store.SaveAsync(StateTestDirectory.Document(Camera(), Mechanism(StateVocabulary.Mic, StateVocabulary.Unmuted)));

        var report = await engine.RestoreAllAsync();

        Assert.True(report.IsComplete);
        Assert.Equal(2, report.RestoredCount);
        Assert.Equal(0, report.SkippedCount);
        Assert.Equal(0, report.FailedCount);
        Assert.True(report.StateWritten);
        Assert.False(File.Exists(directory.StatePath));
    }

    [Fact]
    public async Task FailedEntry_IsKeptAndReported()
    {
        using var directory = new StateTestDirectory();
        var registry = new RestorerRegistry();
        registry.Register(new ScriptedDeviceRestorer(
            StateVocabulary.Camera,
            _ => RestoreAttempt.Failed("pnputil returned 5")));
        var (engine, store, logger) = Create(directory, registry);

        await store.SaveAsync(StateTestDirectory.Document(Camera()));

        var report = await engine.RestoreAllAsync();

        Assert.False(report.IsComplete);
        Assert.True(report.HasFailures);
        Assert.Equal(1, report.FailedCount);
        Assert.Equal(1, report.RemainingDeviceCount);
        Assert.Contains(logger.Entries, entry => entry.Event == "restore.entry.failed");

        // The record survives, so the next pass can try again.
        var reloaded = await store.LoadAsync();
        Assert.Single(reloaded.Document.Devices);
    }

    [Fact]
    public async Task MissingDevice_IsDroppedWhenTheRestorerSaysTheTargetIsGone()
    {
        using var directory = new StateTestDirectory();
        var registry = new RestorerRegistry();
        registry.Register(new ScriptedDeviceRestorer(
            StateVocabulary.Camera,
            _ => RestoreAttempt.Skipped("device-not-present", keepEntry: false)));
        var (engine, store, _) = Create(directory, registry);

        await store.SaveAsync(StateTestDirectory.Document(Camera()));

        var report = await engine.RestoreAllAsync();

        // Skipped, never counted as restored: the machine did not recover anything.
        Assert.Equal(1, report.SkippedCount);
        Assert.Equal(0, report.RestoredCount);
        Assert.Equal(0, report.RemainingDeviceCount);
        Assert.True(report.IsComplete);
        Assert.False(File.Exists(directory.StatePath));
    }

    [Fact]
    public void BluetoothRestorer_IsRegisteredByDefault()
    {
        var registry = RestorerRegistry.CreateDefault();

        Assert.True(registry.TryGetMechanismRestorer(StateVocabulary.Bluetooth, out var restorer));
        Assert.IsType<BluetoothMechanismRestorer>(restorer);
    }

    [Fact]
    public async Task UnknownMechanism_IsSkippedAndKept()
    {
        using var directory = new StateTestDirectory();
        var (engine, store, _) = Create(directory, RestorerRegistry.CreateDefault());

        await store.SaveAsync(StateTestDirectory.Document(Mechanism("hologram", StateVocabulary.On)));

        var report = await engine.RestoreAllAsync();

        var outcome = Assert.Single(report.Outcomes);
        Assert.Equal(RestoreAttemptKind.Skipped, outcome.Kind);
        Assert.Equal("no-restorer-registered", outcome.Detail);
        Assert.Equal(1, report.RemainingMechanismCount);
    }

    [Fact]
    public async Task UnknownDeviceClass_IsSkippedAndKept()
    {
        using var directory = new StateTestDirectory();
        var (engine, store, _) = Create(directory, RestorerRegistry.CreateDefault());

        await store.SaveAsync(StateTestDirectory.Document(new StateDeviceEntry
        {
            InstanceId = @"ROOT\SOMETHING\0",
            DeviceClass = "hologram-projector",
            PriorEnabled = true,
        }));

        var report = await engine.RestoreAllAsync();

        Assert.Equal(RestoreAttemptKind.Skipped, Assert.Single(report.Outcomes).Kind);
        Assert.Equal(1, report.RemainingDeviceCount);
    }

    [Fact]
    public async Task OneThrowingRestorer_DoesNotStopTheOthers()
    {
        using var directory = new StateTestDirectory();
        var registry = new RestorerRegistry();
        registry.Register(new ScriptedDeviceRestorer(
            StateVocabulary.Camera,
            _ => throw new InvalidOperationException("the device stack vanished")));
        registry.Register(new ScriptedDeviceRestorer(
            StateVocabulary.Wifi,
            _ => RestoreAttempt.Restored()));
        var (engine, store, _) = Create(directory, registry);

        await store.SaveAsync(StateTestDirectory.Document(
            Camera(),
            new StateDeviceEntry { InstanceId = @"PCI\WIFI\0", DeviceClass = StateVocabulary.Wifi, PriorEnabled = true }));

        var report = await engine.RestoreAllAsync();

        Assert.Equal(1, report.FailedCount);
        Assert.Equal(1, report.RestoredCount);
        Assert.Equal(1, report.RemainingDeviceCount);

        var failure = Assert.Single(report.Outcomes, outcome => outcome.Kind == RestoreAttemptKind.Failed);
        Assert.Contains("InvalidOperationException", failure.Detail);

        // Only the entry that failed is still recorded.
        var reloaded = await store.LoadAsync();
        Assert.Equal(StateVocabulary.Camera, Assert.Single(reloaded.Document.Devices).DeviceClass);
    }

    [Fact]
    public async Task StaleAppInstance_IsStillRestored()
    {
        using var directory = new StateTestDirectory();
        var registry = new RestorerRegistry();
        registry.Register(new ScriptedMechanismRestorer(
            StateVocabulary.Mic,
            _ => RestoreAttempt.Restored()));
        var (engine, store, _) = Create(directory, registry);

        // A different app session wrote the record: exactly the crash and reboot case.
        await store.SaveAsync(StateTestDirectory.Document(Mechanism(StateVocabulary.Mic, StateVocabulary.Unmuted)) with
        {
            AppInstanceId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
        });

        var report = await engine.RestoreAllAsync();

        Assert.True(report.IsComplete);
        Assert.Equal(1, report.RestoredCount);
        Assert.False(File.Exists(directory.StatePath));
    }

    [Fact]
    public async Task AlreadyRestored_IsResolvedWithoutClaimingAChange()
    {
        using var directory = new StateTestDirectory();
        var registry = new RestorerRegistry();
        registry.Register(new ScriptedMechanismRestorer(
            StateVocabulary.Mic,
            _ => RestoreAttempt.AlreadyRestored("endpoint was already unmuted")));
        var (engine, store, logger) = Create(directory, registry);

        await store.SaveAsync(StateTestDirectory.Document(Mechanism(StateVocabulary.Mic, StateVocabulary.Unmuted)));

        var report = await engine.RestoreAllAsync();

        Assert.Equal(RestoreAttemptKind.AlreadyRestored, Assert.Single(report.Outcomes).Kind);
        Assert.Equal(1, report.RestoredCount);
        Assert.True(report.IsComplete);
        Assert.False(File.Exists(directory.StatePath));

        // Info, not Debug: the service log runs at info, so the per-entry outcome must survive.
        Assert.Contains(logger.Entries, entry =>
            entry.Event == "restore.entry.already-restored" && entry.Level == LogLevel.Information);
    }

    [Fact]
    public async Task NewerSchemaVersion_RefusesWithoutTouchingAnything()
    {
        using var directory = new StateTestDirectory();
        directory.WriteState("{\"schemaVersion\":3,\"writtenAtUtc\":\"2030-01-01T00:00:00Z\"}");
        var registry = new RestorerRegistry();
        var restorer = new ScriptedDeviceRestorer(StateVocabulary.Camera, _ => RestoreAttempt.Restored());
        registry.Register(restorer);
        var (engine, _, logger) = Create(directory, registry);

        var report = await engine.RestoreAllAsync();

        Assert.True(report.IsRefused);
        Assert.Empty(restorer.Calls);
        Assert.Equal(0, report.RestoredCount);
        Assert.False(report.StateWritten);
        Assert.True(File.Exists(directory.StatePath));
        Assert.Contains(logger.Entries, entry => entry.Event == "restore.refused");
    }

    [Fact]
    public async Task PartialStateFile_RestoresWhatItCanAndKeepsTheRest()
    {
        using var directory = new StateTestDirectory();

        // Hand-written, as a half-migrated or foreign file would be: one camera this build can
        // restore, one mechanism it cannot.
        const string id = @"USB\\VID_046D&PID_085E\\7&2b0f8a1c&0&0000";
        directory.WriteState(
            "{\"schemaVersion\":1,\"writtenAtUtc\":\"" + Timestamp + "\",\"appInstanceId\":\"" + AppId + "\","
            + "\"devices\":[{\"instanceId\":\"" + id + "\",\"deviceClass\":\"camera\",\"priorEnabled\":true}],"
            + "\"mechanisms\":[{\"mechanism\":\"hologram\",\"priorState\":\"on\"}],"
            + "\"firewallRules\":[]}");

        var registry = new RestorerRegistry();
        registry.Register(new ScriptedDeviceRestorer(
            StateVocabulary.Camera,
            _ => RestoreAttempt.Restored("enabled and read back")));
        var (engine, store, _) = Create(directory, registry);

        var report = await engine.RestoreAllAsync();

        Assert.Equal(1, report.RestoredCount);
        Assert.Equal(1, report.SkippedCount);
        Assert.False(report.IsComplete);

        var reloaded = await store.LoadAsync();
        Assert.Empty(reloaded.Document.Devices);
        Assert.Equal("hologram", Assert.Single(reloaded.Document.Mechanisms).Mechanism);
    }

    [Fact]
    public async Task FirewallRule_IsSkippedAndKeptUntilThePortActionExists()
    {
        using var directory = new StateTestDirectory();
        var (engine, store, _) = Create(directory, RestorerRegistry.CreateDefault());

        await store.SaveAsync(StateTestDirectory.Document(new StateFirewallRuleEntry
        {
            Name = "DeviceControl.block.443.tcp",
            Port = 443,
            Direction = StateVocabulary.Out,
            Protocol = StateVocabulary.Tcp,
        }));

        var report = await engine.RestoreAllAsync();

        var outcome = Assert.Single(report.Outcomes);
        Assert.Equal(RestoreTarget.FirewallRule, outcome.Target);
        Assert.Equal(RestoreAttemptKind.Skipped, outcome.Kind);
        Assert.Equal("firewall-restore-not-implemented", outcome.Detail);
        Assert.Equal(1, report.RemainingFirewallRuleCount);
    }

    [Fact]
    public async Task RestoredDevicesAndMechanismsShareOnePass()
    {
        using var directory = new StateTestDirectory();
        var registry = new RestorerRegistry();
        var cameraRestorer = new ScriptedDeviceRestorer(StateVocabulary.Camera, _ => RestoreAttempt.Restored());
        var micRestorer = new ScriptedMechanismRestorer(StateVocabulary.Mic, _ => RestoreAttempt.Restored());
        var wifiRestorer = new ScriptedMechanismRestorer(
            StateVocabulary.Wifi,
            _ => RestoreAttempt.Skipped("wifi-restore-not-implemented"));
        registry.Register(cameraRestorer);
        registry.Register(micRestorer);
        registry.Register(wifiRestorer);
        var (engine, store, _) = Create(directory, registry);

        await store.SaveAsync(StateTestDirectory.Document(
            Camera(),
            Mechanism(StateVocabulary.Mic, StateVocabulary.Unmuted),
            Mechanism(StateVocabulary.Wifi, StateVocabulary.On)));

        var report = await engine.RestoreAllAsync();

        Assert.Equal(2, report.RestoredCount);
        Assert.Equal(1, report.SkippedCount);
        Assert.Equal(1, report.RemainingMechanismCount);
        Assert.Single(cameraRestorer.Calls);
        Assert.Single(micRestorer.Calls);
        Assert.Single(wifiRestorer.Calls);

        // The camera and the mic are gone from the record; WiFi stays because this build
        // cannot restore it yet.
        var reloaded = await store.LoadAsync();
        Assert.Empty(reloaded.Document.Devices);
        Assert.Equal(StateVocabulary.Wifi, Assert.Single(reloaded.Document.Mechanisms).Mechanism);
        Assert.True(File.Exists(directory.StatePath));
    }

    [Fact]
    public async Task PersistenceFlags_RespectCleanExitVsCrashOrReboot_AndManualForceAllOverrides()
    {
        using var directory = new StateTestDirectory();
        var registry = new RestorerRegistry();
        var camRestorer = new ScriptedDeviceRestorer(StateVocabulary.Camera, _ => RestoreAttempt.Restored());
        var wifiRestorer = new ScriptedDeviceRestorer(StateVocabulary.Wifi, _ => RestoreAttempt.Restored());
        var micRestorer = new ScriptedMechanismRestorer(StateVocabulary.Mic, _ => RestoreAttempt.Restored());
        registry.Register(camRestorer);
        registry.Register(wifiRestorer);
        registry.Register(micRestorer);
        var (engine, store, logger) = Create(directory, registry);

        await store.SaveAsync(StateTestDirectory.Document(
            new StateDeviceEntry
            {
                InstanceId = @"USB\CAM\1",
                DeviceClass = StateVocabulary.Camera,
                PriorEnabled = true,
                PersistOnCleanExit = true,
                PersistOnReboot = true,
            },
            new StateDeviceEntry
            {
                InstanceId = @"PCI\WIFI\1",
                DeviceClass = StateVocabulary.Wifi,
                PriorEnabled = true,
                PersistOnCleanExit = false,
                PersistOnReboot = false,
            },
            new StateMechanismEntry
            {
                Mechanism = StateVocabulary.Mic,
                PriorState = StateVocabulary.Unmuted,
                PersistOnCleanExit = true,
                PersistOnReboot = false,
            }));

        // 1. Clean exit restores WiFi (non-persistent), keeps Camera and Mic off.
        var cleanReport = await engine.RestoreAllAsync(RestoreTriggerKind.CleanExit);
        Assert.Equal(1, cleanReport.RestoredCount);
        Assert.Equal(2, cleanReport.PersistedCount);
        Assert.Equal(0, cleanReport.ActionableRemainingCount);
        Assert.Equal(new[] { StateVocabulary.Mic, StateVocabulary.Camera }, cleanReport.PersistedFamilies);
        Assert.Single(wifiRestorer.Calls);
        Assert.Empty(camRestorer.Calls);
        Assert.Empty(micRestorer.Calls);
        Assert.Contains(logger.Entries, e => e.Event == "restore.persisted");

        // 2. Crash or reboot restores Mic (PersistOnReboot=false), keeps Camera (PersistOnReboot=true).
        var crashReport = await engine.RestoreAllAsync(RestoreTriggerKind.CrashOrReboot);
        Assert.Equal(1, crashReport.RestoredCount);
        Assert.Equal(1, crashReport.PersistedCount);
        Assert.Equal(0, crashReport.ActionableRemainingCount);
        Assert.Equal(new[] { StateVocabulary.Camera }, crashReport.PersistedFamilies);
        Assert.Single(micRestorer.Calls);
        Assert.Empty(camRestorer.Calls);

        // 3. Manual Force All (--restore / Restore All) overrides reboot persistence and deletes state file.
        var manualReport = await engine.RestoreAllAsync(RestoreTriggerKind.ManualForceAll);
        Assert.True(manualReport.IsComplete);
        Assert.Equal(1, manualReport.RestoredCount);
        Assert.Equal(0, manualReport.PersistedCount);
        Assert.Single(camRestorer.Calls);
        Assert.False(File.Exists(directory.StatePath));
    }
}
