using System.Text.Json;
using DeviceControl.Service.Windows.State;
using Xunit;

namespace DeviceControl.Integration.Windows.State;

public sealed class StateStoreTests
{
    private const string Timestamp = "2026-10-31T09:12:44.1234567+00:00";
    private const string AppId = "9f1c2b7e-4a55-4c2e-9a1f-6d3f0c2b8e11";

    private static string Json(
        string devices = "[]",
        string mechanisms = "[]",
        string rules = "[]",
        int version = 1,
        string writtenAt = Timestamp) =>
        "{\"schemaVersion\":" + version
        + ",\"writtenAtUtc\":\"" + writtenAt
        + "\",\"appInstanceId\":\"" + AppId
        + "\",\"devices\":" + devices
        + ",\"mechanisms\":" + mechanisms
        + ",\"firewallRules\":" + rules + "}";

    private static StateDeviceEntry Camera(string instanceId = @"USB\VID_046D&PID_085E\7&2b0f8a1c&0&0000") =>
        new()
        {
            InstanceId = instanceId,
            DeviceClass = StateVocabulary.Camera,
            PriorEnabled = true,
            ActionId = "camera.off",
        };

    [Fact]
    public async Task AbsentFile_LoadsAsAbsentAndLeavesNothingToRestore()
    {
        using var directory = new StateTestDirectory();
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Absent, result.Status);
        Assert.True(result.IsUsable);
        Assert.True(result.Document.IsEmpty);
        Assert.Null(result.Message);
    }

    [Fact]
    public async Task SaveThenLoad_RoundTripsEveryField()
    {
        using var directory = new StateTestDirectory();
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        var document = StateTestDirectory.Document(
            Camera(),
            new StateMechanismEntry { Mechanism = StateVocabulary.Mic, PriorState = StateVocabulary.Unmuted, ActionId = "mic.off" });

        Assert.True((await store.SaveAsync(document)).Succeeded);
        var loaded = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Loaded, loaded.Status);
        Assert.Equal(StateSchema.Version, loaded.Document.SchemaVersion);
        Assert.Equal(document.AppInstanceId, loaded.Document.AppInstanceId);
        Assert.Equal(TimeSpan.Zero, loaded.Document.WrittenAtUtc.Offset);

        var device = Assert.Single(loaded.Document.Devices);
        Assert.Equal(@"USB\VID_046D&PID_085E\7&2b0f8a1c&0&0000", device.InstanceId);
        Assert.Equal(StateVocabulary.Camera, device.DeviceClass);
        Assert.True(device.PriorEnabled);
        Assert.Equal("camera.off", device.ActionId);

        var mechanism = Assert.Single(loaded.Document.Mechanisms);
        Assert.Equal(StateVocabulary.Mic, mechanism.Mechanism);
        Assert.Equal(StateVocabulary.Unmuted, mechanism.PriorState);
    }

    [Fact]
    public async Task Save_StampsTheSchemaVersionAndTheWriteTime()
    {
        using var directory = new StateTestDirectory();
        var store = new StateStore(directory.StatePath, new RecordingLogger());
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);

        // A caller must not be able to write a document from another schema version.
        var document = StateTestDirectory.Document(Camera()) with
        {
            SchemaVersion = 99,
            WrittenAtUtc = DateTimeOffset.UnixEpoch,
        };

        Assert.True((await store.SaveAsync(document)).Succeeded);
        var loaded = await store.LoadAsync();

        Assert.Equal(StateSchema.Version, loaded.Document.SchemaVersion);
        Assert.InRange(loaded.Document.WrittenAtUtc, before, DateTimeOffset.UtcNow.AddSeconds(5));
        Assert.Equal(TimeSpan.Zero, loaded.Document.WrittenAtUtc.Offset);
    }

    [Fact]
    public async Task EmptyDocument_DeletesTheFile()
    {
        using var directory = new StateTestDirectory();
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        Assert.True((await store.SaveAsync(StateTestDirectory.Document(Camera()))).Succeeded);
        Assert.True(File.Exists(directory.StatePath));

        var cleared = await store.ClearAsync();

        Assert.True(cleared.Succeeded);
        Assert.True(cleared.RemovedFile);
        Assert.False(File.Exists(directory.StatePath));
    }

    [Fact]
    public async Task Save_CreatesAMissingDirectory()
    {
        using var directory = new StateTestDirectory();
        var nested = Path.Combine(directory.Root, "state", "state.json");
        var store = new StateStore(nested, new RecordingLogger());

        var result = await store.SaveAsync(StateTestDirectory.Document(Camera()));

        Assert.True(result.Succeeded, result.Message);
        Assert.True(File.Exists(nested));
    }

    [Fact]
    public async Task CorruptJson_IsQuarantinedAndTheStoreStartsEmpty()
    {
        using var directory = new StateTestDirectory();
        directory.WriteState("{ this is not json");
        var logger = new RecordingLogger();
        var store = new StateStore(directory.StatePath, logger);

        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Corrupt, result.Status);
        Assert.True(result.IsUsable);
        Assert.True(result.Document.IsEmpty);
        Assert.NotNull(result.QuarantinePath);
        Assert.True(File.Exists(result.QuarantinePath));
        Assert.Equal("{ this is not json", File.ReadAllText(result.QuarantinePath));
        Assert.StartsWith("state.corrupt-", Path.GetFileName(result.QuarantinePath));
        Assert.False(File.Exists(directory.StatePath));
        Assert.Contains(logger.Entries, entry => entry.Event == "state.corrupt");
    }

    [Fact]
    public async Task MissingSchemaVersion_IsQuarantined()
    {
        using var directory = new StateTestDirectory();
        directory.WriteState("{\"writtenAtUtc\":\"" + Timestamp + "\",\"appInstanceId\":\"" + AppId + "\"}");
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Corrupt, result.Status);
        Assert.NotNull(result.QuarantinePath);
    }

    [Fact]
    public async Task NewerSchemaVersion_IsRefusedAndTheFileIsUntouched()
    {
        using var directory = new StateTestDirectory();
        var original = "{\"schemaVersion\":3,\"writtenAtUtc\":\"2030-01-01T00:00:00Z\",\"somethingNew\":true}";
        directory.WriteState(original);
        var logger = new RecordingLogger();
        var store = new StateStore(directory.StatePath, logger);

        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.UnsupportedVersion, result.Status);
        Assert.False(result.IsUsable);
        Assert.Null(result.QuarantinePath);
        Assert.Equal(original, File.ReadAllText(directory.StatePath));
        Assert.Contains(logger.Entries, entry => entry.Event == "state.unsupported-version");
    }

    [Fact]
    public async Task NewerSchemaVersion_RefusesAnUpdateWithoutRunningIt()
    {
        using var directory = new StateTestDirectory();
        var original = "{\"schemaVersion\":3,\"writtenAtUtc\":\"2030-01-01T00:00:00Z\"}";
        directory.WriteState(original);
        var store = new StateStore(directory.StatePath, new RecordingLogger());
        var ran = false;

        var result = await store.UpdateAsync(
            (_, _) =>
            {
                ran = true;
                return ValueTask.FromResult(StateTestDirectory.Document(Camera()));
            });

        Assert.True(result.IsRefused);
        Assert.False(ran);
        Assert.Equal(original, File.ReadAllText(directory.StatePath));
    }

    [Fact]
    public async Task NonUtcTimestamp_IsQuarantined()
    {
        using var directory = new StateTestDirectory();
        directory.WriteState(Json(writtenAt: "2026-10-31T09:12:44+02:00"));
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Corrupt, result.Status);
        Assert.Contains("writtenAtUtc", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UtcTimestampWithZ_IsAccepted()
    {
        using var directory = new StateTestDirectory();
        directory.WriteState(Json(writtenAt: "2026-10-31T09:12:44Z"));
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Loaded, result.Status);
        Assert.Equal(TimeSpan.Zero, result.Document.WrittenAtUtc.Offset);
    }

    [Fact]
    public async Task UnknownMechanism_IsKeptSoANewerBuildCanStillRestoreIt()
    {
        using var directory = new StateTestDirectory();
        directory.WriteState(Json(mechanisms: "[{\"mechanism\":\"hologram\",\"priorState\":\"on\"}]"));
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Loaded, result.Status);
        var mechanism = Assert.Single(result.Document.Mechanisms);
        Assert.Equal("hologram", mechanism.Mechanism);

        // And it survives a rewrite, rather than being normalised away.
        Assert.True((await store.SaveAsync(result.Document)).Succeeded);
        var reloaded = await store.LoadAsync();
        Assert.Equal("hologram", Assert.Single(reloaded.Document.Mechanisms).Mechanism);
    }

    [Fact]
    public async Task DuplicateDevice_FoldsToTheLastEntry()
    {
        using var directory = new StateTestDirectory();
        const string id = @"USB\VID_046D&PID_085E\7&2b0f8a1c&0&0000";
        directory.WriteState(Json(devices:
            "[{\"instanceId\":\"" + id.Replace("\\", "\\\\") + "\",\"deviceClass\":\"camera\",\"priorEnabled\":true},"
            + "{\"instanceId\":\"" + id.Replace("\\", "\\\\") + "\",\"deviceClass\":\"camera\",\"priorEnabled\":false}]"));
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Loaded, result.Status);
        Assert.False(Assert.Single(result.Document.Devices).PriorEnabled);
        Assert.Contains("appeared twice", Assert.Single(result.Warnings));
    }

    [Fact]
    public async Task StructurallyInvalidEntry_IsDroppedAndTheRestSurvive()
    {
        using var directory = new StateTestDirectory();
        const string id = @"USB\VID_046D&PID_085E\7&2b0f8a1c&0&0000";
        directory.WriteState(Json(devices:
            // "Camera" is not a well-formed key: keys are lowercase tokens.
            "[{\"instanceId\":\"other\",\"deviceClass\":\"Camera\",\"priorEnabled\":true},"
            + "{\"instanceId\":\"" + id.Replace("\\", "\\\\") + "\",\"deviceClass\":\"camera\",\"priorEnabled\":true}]"));
        var logger = new RecordingLogger();
        var store = new StateStore(directory.StatePath, logger);

        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Loaded, result.Status);
        Assert.Equal("camera", Assert.Single(result.Document.Devices).DeviceClass);
        Assert.Single(result.Warnings);
        Assert.Contains(logger.Entries, entry => entry.Event == "state.entry.dropped");
    }

    [Fact]
    public async Task LeftoverTemporaryFile_IsRemovedOnLoad()
    {
        using var directory = new StateTestDirectory();
        directory.WriteState(Json(devices:
            "[{\"instanceId\":\"dev-1\",\"deviceClass\":\"camera\",\"priorEnabled\":true}]"));
        var leftover = directory.StatePath + StateSchema.TemporaryExtension;
        File.WriteAllText(leftover, "{\"schemaVersion\":1");

        var store = new StateStore(directory.StatePath, new RecordingLogger());
        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Loaded, result.Status);
        Assert.False(File.Exists(leftover));
    }

    [Fact]
    public async Task Save_RefusesToOverwriteACorruptFileWithoutALoadFirst()
    {
        using var directory = new StateTestDirectory();
        directory.WriteState("{ not json");
        var logger = new RecordingLogger();
        var store = new StateStore(directory.StatePath, logger);

        var save = await store.SaveAsync(StateTestDirectory.Document(Camera()));
        var clear = await store.ClearAsync();

        Assert.False(save.Succeeded);
        Assert.False(clear.Succeeded);
        Assert.Equal("{ not json", File.ReadAllText(directory.StatePath));
        Assert.Contains(logger.Entries, entry => entry.Event == "state.write.refused");
    }

    [Fact]
    public async Task Clear_DoesNotDeleteAFileFromANewerSchemaVersion()
    {
        using var directory = new StateTestDirectory();
        var original = "{\"schemaVersion\":3}";
        directory.WriteState(original);
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        Assert.False((await store.ClearAsync()).Succeeded);
        Assert.Equal(original, File.ReadAllText(directory.StatePath));
    }

    [Fact]
    public async Task Save_RefusesADocumentWithAnInvalidEntry()
    {
        using var directory = new StateTestDirectory();
        var logger = new RecordingLogger();
        var store = new StateStore(directory.StatePath, logger);

        // A blank instance id would be dropped on the next load, so writing it would silently
        // shorten the restore record.
        var result = await store.SaveAsync(StateTestDirectory.Document(new StateDeviceEntry
        {
            InstanceId = " ",
            DeviceClass = StateVocabulary.Camera,
            PriorEnabled = true,
        }));

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(directory.StatePath));
        Assert.Contains(logger.Entries, entry => entry.Event == "state.write.refused");
    }

    [Fact]
    public async Task NullCollection_IsTreatedAsCorruptionRatherThanAnEmptyState()
    {
        using var directory = new StateTestDirectory();
        directory.WriteState(Json(devices: "null"));
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        var result = await store.LoadAsync();

        // Silently reading null as "nothing to restore" would lose every device record.
        Assert.Equal(StateLoadStatus.Corrupt, result.Status);
        Assert.NotNull(result.QuarantinePath);
    }

    [Fact]
    public async Task Save_IsAtomicForAConcurrentReader()
    {
        // A reader without FILE_SHARE_DELETE would make a naive replace fail; the store must
        // either replace cleanly or retry, and the reader must never observe a partial file.
        using var directory = new StateTestDirectory();
        var store = new StateStore(directory.StatePath, new RecordingLogger());
        await store.SaveAsync(StateTestDirectory.Document(Camera()));

        var failure = (string?)null;
        var stop = 0;

        var reader = Task.Run(() =>
        {
            while (Volatile.Read(ref stop) == 0)
            {
                try
                {
                    var text = File.ReadAllText(directory.StatePath);
                    using var parsed = JsonDocument.Parse(text);
                    if (parsed.RootElement.GetProperty("schemaVersion").GetInt32() != StateSchema.Version)
                    {
                        failure = "the reader saw an unexpected schema version";
                        return;
                    }
                }
                catch (IOException)
                {
                    // A sharing violation while the replace is in flight, or the brief window
                    // in which the file is being replaced. Try again.
                }
                catch (UnauthorizedAccessException)
                {
                    // Same transient window, seen as an access failure instead.
                }
                catch (JsonException exception)
                {
                    failure = "the reader saw a partial document: " + exception.Message;
                    return;
                }
            }
        });

        try
        {
            for (var i = 0; i < 40; i++)
            {
                var result = await store.SaveAsync(StateTestDirectory.Document(Camera("dev-" + i)));
                Assert.True(result.Succeeded, result.Message);
            }
        }
        finally
        {
            Volatile.Write(ref stop, 1);
        }

        await reader;
        Assert.Null(failure);
    }

    [Fact]
    public async Task V1StateFile_MigratesCleanlyToV2WithFalsePersistenceDefaults_AndCanBeResaved()
    {
        using var directory = new StateTestDirectory();
        const string deviceId = @"USB\VID_046D&PID_085E\7&2b0f8a1c&0&0000";
        directory.WriteState(Json(
            devices: "[{\"instanceId\":\"" + deviceId.Replace("\\", "\\\\") + "\",\"deviceClass\":\"camera\",\"priorEnabled\":true,\"actionId\":\"camera.off\"}]",
            mechanisms: "[{\"mechanism\":\"mic\",\"priorState\":\"unmuted\",\"actionId\":\"mic.off\"}]",
            version: 1));
        var logger = new RecordingLogger();
        var store = new StateStore(directory.StatePath, logger);

        var loaded = await store.LoadAsync();
        Assert.Equal(StateLoadStatus.Loaded, loaded.Status);
        Assert.Equal(StateSchema.Version, loaded.Document.SchemaVersion);
        Assert.Contains(logger.Entries, e => e.Event == "state.migrated");

        var dev = Assert.Single(loaded.Document.Devices);
        Assert.False(dev.PersistOnCleanExit);
        Assert.False(dev.PersistOnReboot);

        var mech = Assert.Single(loaded.Document.Mechanisms);
        Assert.False(mech.PersistOnCleanExit);
        Assert.False(mech.PersistOnReboot);

        var save = await store.SaveAsync(loaded.Document);
        Assert.True(save.Succeeded, save.Message);
        using var reparsed = JsonDocument.Parse(await File.ReadAllTextAsync(directory.StatePath));
        Assert.Equal(StateSchema.Version, reparsed.RootElement.GetProperty("schemaVersion").GetInt32());
    }

    [Fact]
    public async Task OlderZeroSchemaVersion_IsStillQuarantined()
    {
        using var directory = new StateTestDirectory();
        directory.WriteState(Json(version: 0));
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Corrupt, result.Status);
        Assert.NotNull(result.QuarantinePath);
    }

    [Fact]
    public async Task NonEmptyLegacyFirewallRules_IsQuarantined()
    {
        using var directory = new StateTestDirectory();
        directory.WriteState(Json(
            rules: "[{\"name\":\"DeviceControl.block.443.tcp\",\"port\":443,\"direction\":\"out\",\"protocol\":\"tcp\"}]",
            version: 1));
        var store = new StateStore(directory.StatePath, new RecordingLogger());

        var result = await store.LoadAsync();

        Assert.Equal(StateLoadStatus.Corrupt, result.Status);
        Assert.NotNull(result.QuarantinePath);
    }
}
