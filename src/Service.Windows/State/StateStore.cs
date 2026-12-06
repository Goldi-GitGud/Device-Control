using System.Globalization;
using System.Text.Json;
using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.State;

public sealed class StateStore
{
    private const int MaximumInstanceIdLength = 512;
    private const int MaximumRuleNameLength = 256;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly string _filePath;

    public StateStore(string filePath, ILogger logger, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = timeProvider ?? TimeProvider.System;
    }

    public string FilePath => _filePath;

    public async ValueTask<StateLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return LoadCore();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask<StateSaveResult> SaveAsync(
        StateDocument document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return SaveCore(document);
        }
        finally
        {
            _gate.Release();
        }
    }

    public ValueTask<StateSaveResult> ClearAsync(CancellationToken cancellationToken = default) =>
        SaveAsync(StateDocument.Empty, cancellationToken);

    public async ValueTask<StateUpdateResult> UpdateAsync(
        Func<StateDocument, CancellationToken, ValueTask<StateDocument>> update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var loaded = LoadCore();
            if (!loaded.IsUsable)
            {
                _logger.Error(
                    "State update refused: the existing file must not be replaced (" + loaded.Message + ").",
                    "state.update.refused");
                return new StateUpdateResult { Loaded = loaded, Saved = null };
            }

            var next = await update(loaded.Document, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The state update callback returned null.");

            return new StateUpdateResult { Loaded = loaded, Saved = SaveCore(next) };
        }
        finally
        {
            _gate.Release();
        }
    }

    private StateLoadResult LoadCore()
    {
        RemoveLeftoverTemporaryFile();

        if (!File.Exists(_filePath))
        {
            return StateLoadResult.Absent();
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(_filePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(
                "State file could not be read: " + exception.Message + ". It is left untouched.",
                "state.unreadable");
            return StateLoadResult.Unreadable("the file could not be read: " + exception.Message);
        }

        var version = ReadSchemaVersion(bytes, out var versionProblem);
        if (versionProblem is not null)
        {
            return Quarantine(versionProblem);
        }

        if (version > StateSchema.Version)
        {
            _logger.Error(
                "State file uses schema version " + version + " but this build understands "
                    + StateSchema.Version + ". It is left untouched; restore is skipped.",
                "state.unsupported-version");
            return StateLoadResult.UnsupportedVersion(
                "schema version " + version + " is newer than this build understands");
        }

        if (version < StateSchema.MinimumSupportedVersion)
        {
            return Quarantine("schema version " + version + " is older than this build understands");
        }

        StateDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<StateDocument>(bytes, StateJson.Options);
        }
        catch (JsonException exception)
        {
            return Quarantine("the document is not valid: " + exception.Message);
        }

        if (document is null)
        {
            return Quarantine("the document is empty");
        }

        if (document.WrittenAtUtc.Offset != TimeSpan.Zero)
        {
            // A local time in this field means nothing after a reboot; treat it as corruption
            // rather than guessing which offset the writer meant.
            return Quarantine("writtenAtUtc is not UTC");
        }

        var (clean, warnings) = Normalize(document);
        foreach (var warning in warnings)
        {
            _logger.Warning("State file: " + warning, "state.entry.dropped");
        }

        if (version < StateSchema.Version)
        {
            clean = clean with { SchemaVersion = StateSchema.Version };
            _logger.Info(
                "State file schema v" + version + " migrated in memory to v" + StateSchema.Version + ".",
                "state.migrated");
        }

        _logger.Info(
            "State file loaded: " + clean.Devices.Count + " device(s), " + clean.Mechanisms.Count
                + " mechanism(s), " + clean.FirewallRules.Count + " firewall rule(s).",
            "state.loaded");

        return StateLoadResult.Loaded(clean, warnings);
    }

    private StateSaveResult SaveCore(StateDocument document)
    {
        var refusal = CheckExistingFile();
        if (refusal is not null)
        {
            _logger.Error(
                "State file was not written: " + refusal.Message,
                "state.write.refused");
            return refusal;
        }

        var stamped = document with
        {
            SchemaVersion = StateSchema.Version,
            WrittenAtUtc = _time.GetUtcNow(),
        };

        // Never write a file this build would itself drop entries from on the next load: a
        // caller bug must surface here, not as a silently shortened restore record. A
        // duplicate is not a bug — the last entry wins either way — so it is only a warning.
        var invalid = DescribeInvalidEntries(stamped);
        if (invalid.Count > 0)
        {
            var message = "the document contains invalid entries: " + string.Join("; ", invalid);
            _logger.Error("State file was not written: " + message, "state.write.refused");
            return StateSaveResult.Failure(message);
        }

        if (stamped.IsEmpty)
        {
            return DeleteCore();
        }

        var directory = Path.GetDirectoryName(_filePath);
        var temporaryPath = _filePath + StateSchema.TemporaryExtension;

        try
        {
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using (var stream = new FileStream(
                temporaryPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, stamped, StateJson.Options);
                stream.WriteByte((byte)'\n');
                stream.Flush(flushToDisk: true);
            }

            // Replace is a metadata operation on the same volume: the destination is either
            // the old file or the complete new one.
            ReplaceAtomically(temporaryPath, _filePath);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.Error(
                "State file could not be written: " + exception.Message,
                "state.write.failed");
            return StateSaveResult.Failure(exception.Message);
        }
        finally
        {
            TryDelete(temporaryPath);
        }

        _logger.Info(
            "State file written: " + stamped.Devices.Count + " device(s), " + stamped.Mechanisms.Count
                + " mechanism(s), " + stamped.FirewallRules.Count + " firewall rule(s).",
            "state.written");

        return StateSaveResult.Ok();
    }

    private static void ReplaceAtomically(string temporaryPath, string targetPath)
    {
        const int maximumWaitMilliseconds = 2000;
        const int delayMilliseconds = 20;

        var started = Environment.TickCount64;

        while (true)
        {
            try
            {
                File.Move(temporaryPath, targetPath, overwrite: true);
                return;
            }
            catch (Exception exception) when (
                (exception is IOException or UnauthorizedAccessException)
                && Environment.TickCount64 - started < maximumWaitMilliseconds)
            {
                // Windows reports an open reader as a sharing violation (IOException) or, when
                // the reader did not ask for delete sharing, as ERROR_ACCESS_DENIED.
                Thread.Sleep(delayMilliseconds);
            }
        }
    }

    private StateSaveResult DeleteCore()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                File.Delete(_filePath);
                _logger.Info("State file cleared: nothing left to restore.", "state.cleared");
                return StateSaveResult.Ok("nothing left to restore", removedFile: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(
                "State file could not be removed: " + exception.Message,
                "state.write.failed");
            return StateSaveResult.Failure(exception.Message);
        }

        return StateSaveResult.Ok("nothing left to restore");
    }

    private StateSaveResult? CheckExistingFile()
    {
        if (!File.Exists(_filePath))
        {
            return null;
        }

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(_filePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return StateSaveResult.Failure("the existing file could not be read: " + exception.Message);
        }

        var version = ReadSchemaVersion(bytes, out var problem);
        if (problem is not null)
        {
            return StateSaveResult.Failure(
                "the existing file cannot be interpreted (" + problem + "); load it first so it can be quarantined");
        }

        if (version < StateSchema.MinimumSupportedVersion || version > StateSchema.Version)
        {
            return StateSaveResult.Failure(
                "the existing file uses schema version " + version
                    + " and is left untouched; load it first so a decision is recorded");
        }

        return null;
    }

    private static int ReadSchemaVersion(byte[] bytes, out string? problem)
    {
        problem = null;

        JsonDocument probe;
        try
        {
            probe = JsonDocument.Parse(
                bytes,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                });
        }
        catch (JsonException exception)
        {
            problem = "the file is not valid JSON: " + exception.Message;
            return 0;
        }

        using (probe)
        {
            if (probe.RootElement.ValueKind != JsonValueKind.Object)
            {
                problem = "the document is not a JSON object";
                return 0;
            }

            if (!probe.RootElement.TryGetProperty("schemaVersion", out var element)
                || element.ValueKind != JsonValueKind.Number
                || !element.TryGetInt32(out var version))
            {
                problem = "schemaVersion is missing or not an integer";
                return 0;
            }

            return version;
        }
    }

    private static (StateDocument Document, List<string> Warnings) Normalize(StateDocument document)
    {
        var warnings = new List<string>();

        var devices = new List<StateDeviceEntry>();
        var deviceIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Devices)
        {
            if (!IsAcceptableDevice(entry))
            {
                warnings.Add("dropped a device entry with a blank or malformed identity");
                continue;
            }

            if (deviceIndex.TryGetValue(entry.InstanceId, out var existing))
            {
                warnings.Add("device '" + entry.InstanceId + "' appeared twice; the last entry wins");
                devices[existing] = entry;
                continue;
            }

            deviceIndex[entry.InstanceId] = devices.Count;
            devices.Add(entry);
        }

        var mechanisms = new List<StateMechanismEntry>();
        var mechanismIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.Mechanisms)
        {
            if (!IsAcceptableMechanism(entry))
            {
                warnings.Add("dropped a mechanism entry with a blank or malformed key");
                continue;
            }

            if (mechanismIndex.TryGetValue(entry.Mechanism, out var existing))
            {
                warnings.Add("mechanism '" + entry.Mechanism + "' appeared twice; the last entry wins");
                mechanisms[existing] = entry;
                continue;
            }

            mechanismIndex[entry.Mechanism] = mechanisms.Count;
            mechanisms.Add(entry);
        }

        var rules = new List<StateFirewallRuleEntry>();
        var ruleIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.FirewallRules)
        {
            if (!IsAcceptableRule(entry))
            {
                warnings.Add("dropped a firewall rule entry with an invalid name, port, direction or protocol");
                continue;
            }

            if (ruleIndex.TryGetValue(entry.Name, out var existing))
            {
                warnings.Add("firewall rule '" + entry.Name + "' appeared twice; the last entry wins");
                rules[existing] = entry;
                continue;
            }

            ruleIndex[entry.Name] = rules.Count;
            rules.Add(entry);
        }

        return (document with { Devices = devices, Mechanisms = mechanisms, FirewallRules = rules }, warnings);
    }

    private static List<string> DescribeInvalidEntries(StateDocument document)
    {
        var invalid = new List<string>();

        for (var index = 0; index < document.Devices.Count; index++)
        {
            if (!IsAcceptableDevice(document.Devices[index]))
            {
                invalid.Add("devices[" + index + "] has a blank or malformed identity or class");
            }
        }

        for (var index = 0; index < document.Mechanisms.Count; index++)
        {
            if (!IsAcceptableMechanism(document.Mechanisms[index]))
            {
                invalid.Add("mechanisms[" + index + "] has a blank or malformed mechanism or prior state");
            }
        }

        for (var index = 0; index < document.FirewallRules.Count; index++)
        {
            if (!IsAcceptableRule(document.FirewallRules[index]))
            {
                invalid.Add("firewallRules[" + index + "] has an invalid name, port, direction or protocol");
            }
        }

        return invalid;
    }

    private static bool IsAcceptableDevice(StateDeviceEntry? entry) =>
        entry is not null
        && IsAcceptableText(entry.InstanceId, MaximumInstanceIdLength)
        && StateVocabulary.IsWellFormedKey(entry.DeviceClass);

    private static bool IsAcceptableMechanism(StateMechanismEntry? entry) =>
        entry is not null
        && StateVocabulary.IsWellFormedKey(entry.Mechanism)
        && StateVocabulary.IsWellFormedKey(entry.PriorState);

    private static bool IsAcceptableRule(StateFirewallRuleEntry? entry) =>
        entry is not null
        && IsAcceptableText(entry.Name, MaximumRuleNameLength)
        && entry.Port is >= 1 and <= 65535
        && entry.Direction is StateVocabulary.In or StateVocabulary.Out
        && entry.Protocol is StateVocabulary.Tcp or StateVocabulary.Udp;

    private static bool IsAcceptableText(string? value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maximumLength
        && !value.Any(char.IsControl);

    private StateLoadResult Quarantine(string message)
    {
        var quarantinePath = NextQuarantinePath();

        try
        {
            File.Move(_filePath, quarantinePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Error(
                "State file is unusable (" + message + ") and could not be moved aside: "
                    + exception.Message + ". It is left untouched.",
                "state.unreadable");
            return StateLoadResult.Unreadable(
                message + "; the file could not be moved aside: " + exception.Message);
        }

        _logger.Error(
            "State file is unusable (" + message + "). Moved to " + quarantinePath
                + "; continuing with an empty state.",
            "state.corrupt");

        return StateLoadResult.Corrupt(message, quarantinePath);
    }

    private string NextQuarantinePath()
    {
        var directory = Path.GetDirectoryName(_filePath) ?? Directory.GetCurrentDirectory();
        var stamp = _time.GetUtcNow().ToString("yyyyMMdd-HHmmssfff'Z'", CultureInfo.InvariantCulture);
        var candidate = Path.Combine(directory, StateSchema.QuarantinePrefix + stamp + ".json");

        for (var suffix = 2; File.Exists(candidate); suffix++)
        {
            candidate = Path.Combine(
                directory,
                StateSchema.QuarantinePrefix + stamp + "-" + suffix + ".json");
        }

        return candidate;
    }

    private void RemoveLeftoverTemporaryFile()
    {
        var temporaryPath = _filePath + StateSchema.TemporaryExtension;
        try
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
                _logger.Warning(
                    "Removed an interrupted state write: " + temporaryPath,
                    "state.temporary.removed");
            }
        }
        catch (IOException exception)
        {
            // A leftover temporary file is harmless: the next save recreates it.
            _logger.Debug(
                "Could not remove the interrupted state write: " + exception.Message,
                "state.temporary.removal-failed");
        }
        catch (UnauthorizedAccessException exception)
        {
            _logger.Debug(
                "Could not remove the interrupted state write: " + exception.Message,
                "state.temporary.removal-failed");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: the temporary name cannot be mistaken for the real file.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above.
        }
    }
}
