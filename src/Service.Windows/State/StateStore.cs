using System.Globalization;
using System.Text.Json;
using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.State;

/// <summary>
/// Owns <c>state.json</c>: reads it, writes it atomically, and refuses to destroy one it cannot
/// read.
/// </summary>
/// <remarks>
/// <para>
/// <b>One writer.</b> Every public operation takes the same gate, so two action completions
/// cannot interleave a read-modify-write and lose an entry. The gate is a semaphore rather
/// than a lock because an update callback may await a restorer.
/// </para>
/// <para>
/// <b>Atomic.</b> A save writes <c>state.json.tmp</c> with write-through, flushes it to disk,
/// then replaces the target in one metadata operation. A reader sees the old file or the new
/// one, never a truncated mix.
/// </para>
/// <para>
/// <b>Fail closed.</b> A file that cannot be understood is moved aside as
/// <c>state.corrupt-&lt;UTC&gt;.json</c> and the caller continues with an empty document. A file
/// from a newer schema version, or one that cannot be read at all, is left alone and every
/// write is refused: this build has no right to overwrite a record it cannot interpret.
/// </para>
/// </remarks>
public sealed class StateStore
{
    private const int MaximumInstanceIdLength = 512;
    private const int MaximumRuleNameLength = 256;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly string _filePath;

    /// <summary>Creates a store for one state file.</summary>
    /// <param name="filePath">Absolute path, normally <c>ServicePaths.StateFilePath</c>.</param>
    /// <param name="logger">The service log.</param>
    /// <param name="timeProvider">Clock used for the write stamp; defaults to the system clock.</param>
    /// <exception cref="ArgumentException"><paramref name="filePath"/> is null, empty or whitespace.</exception>
    public StateStore(string filePath, ILogger logger, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>The absolute path this store owns.</summary>
    public string FilePath => _filePath;

    /// <summary>Reads the state file.</summary>
    /// <remarks>
    /// A missing file is <see cref="StateLoadStatus.Absent"/>, the normal case on a fresh
    /// install. Corruption is repaired by quarantine, never by deletion.
    /// </remarks>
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

    /// <summary>Writes the document, or deletes the file when there is nothing to restore.</summary>
    /// <remarks>
    /// <see cref="StateDocument.WrittenAtUtc"/> and <see cref="StateDocument.SchemaVersion"/>
    /// are stamped here, so a caller cannot write a document from a different schema version.
    /// A file that must not be replaced makes the save fail without touching anything.
    /// </remarks>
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

    /// <summary>Deletes the state file; "nothing to restore" has exactly one representation.</summary>
    public ValueTask<StateSaveResult> ClearAsync(CancellationToken cancellationToken = default) =>
        SaveAsync(StateDocument.Empty, cancellationToken);

    /// <summary>
    /// Reads, changes and writes the document under one gate, so a concurrent change cannot be
    /// lost between the read and the write.
    /// </summary>
    /// <param name="update">
    /// Produces the document to store. Returning an empty document deletes the file.
    /// </param>
    /// <param name="cancellationToken">Cancellation for the update and the write.</param>
    /// <remarks>
    /// When the existing file must not be replaced (a newer schema version, or an unreadable
    /// file) the callback is never invoked and <see cref="StateUpdateResult.IsRefused"/> is
    /// true. The callback must not call back into this store: it already holds the gate.
    /// </remarks>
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

        if (version < StateSchema.Version)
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

    /// <summary>
    /// Replaces the target in one metadata operation, retrying while another process holds it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The destination is either the old file or the complete new one, never a mix: a rename
    /// over an existing file is a single directory update, not a copy.
    /// </para>
    /// <para>
    /// A reader that opened the file without <c>FILE_SHARE_DELETE</c> — a human inspecting it,
    /// an uninstaller checking whether state exists — blocks the directory update for as long
    /// as it holds the handle. No API can bypass the sharing mode, so the only options are to
    /// wait or to fail. The wait is bounded by time, not by attempts, because a loaded machine
    /// must not turn a normal delay into a lost restore record; a handle held longer than the
    /// budget fails the save with a message that names the likely cause.
    /// </para>
    /// </remarks>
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

    /// <summary>
    /// Refuses to replace a file this build cannot read, even when no load happened first.
    /// </summary>
    /// <remarks>
    /// <see cref="UpdateAsync"/> already refuses in that case, but a direct
    /// <see cref="SaveAsync"/> or <see cref="ClearAsync"/> must not be able to erase a restore
    /// record by accident. A corrupt file must be loaded first, so that it is quarantined
    /// rather than overwritten.
    /// </remarks>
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

        if (version != StateSchema.Version)
        {
            return StateSaveResult.Failure(
                "the existing file uses schema version " + version
                    + " and is left untouched; load it first so a decision is recorded");
        }

        return null;
    }

    /// <summary>
    /// Reads <c>schemaVersion</c> without deserialising the rest, so a newer document is
    /// recognised and left alone instead of being reported as corrupt.
    /// </summary>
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

    /// <summary>
    /// Drops structurally invalid entries and folds duplicates, keeping everything this build
    /// cannot act on but can still carry forward.
    /// </summary>
    /// <remarks>
    /// An entry is dropped only when it cannot be interpreted at all (blank identity, malformed
    /// key, impossible port). An entry naming a mechanism or class this build does not know is
    /// kept: deleting it would erase a record a newer build could still restore.
    /// </remarks>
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

    /// <summary>
    /// Names every entry that would be dropped on the next load, one line each.
    /// </summary>
    /// <remarks>
    /// Used before a write, so a caller cannot persist a document this build would silently
    /// shorten when it reads it back. Position, not identity, is reported: the value may be
    /// unprintable, which is often exactly why it is invalid.
    /// </remarks>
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

    /// <summary>
    /// Moves an unusable file aside and continues with an empty document.
    /// </summary>
    /// <remarks>
    /// If the move fails the file is still there and cannot be interpreted, so the load becomes
    /// <see cref="StateLoadStatus.Unreadable"/>: continuing as if the state were empty would
    /// let the next save overwrite a record that might still be recoverable by hand.
    /// </remarks>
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

    /// <summary>Deletes an interrupted write; the real file is authoritative.</summary>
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
