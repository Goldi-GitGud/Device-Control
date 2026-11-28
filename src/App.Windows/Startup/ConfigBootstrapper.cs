using System.Globalization;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Startup;

/// <summary>What <see cref="ConfigBootstrapper.EnsureFileExists"/> did.</summary>
public enum ConfigBootstrapOutcome
{
    /// <summary>The configuration file was already present and was left alone.</summary>
    Existing,

    /// <summary>A default configuration was written.</summary>
    Created,

    /// <summary>The file is missing and could not be created.</summary>
    Failed,
}

/// <summary>Outcome of the configuration bootstrap step.</summary>
public sealed record ConfigBootstrapResult(
    ConfigBootstrapOutcome Outcome,
    string Path,
    IReadOnlyList<ConfigError> Errors)
{
    /// <summary>True when a usable file exists after the call.</summary>
    public bool HasFile => Outcome is ConfigBootstrapOutcome.Existing or ConfigBootstrapOutcome.Created;
}

/// <summary>
/// Outcome of <see cref="ConfigBootstrapper.RestoreDefaults"/>. <see cref="BackupPath"/> is
/// the timestamped copy of the replaced file, or null when there was no file to back up.
/// </summary>
public sealed record ConfigRestoreResult(
    bool Success,
    string Path,
    string? BackupPath,
    IReadOnlyList<ConfigError> Errors);

/// <summary>
/// Creates the configuration directory and a default document when the file is missing, and
/// rewrites it on request. The default is schema version 1, logging at <c>info</c>, panic on
/// every device family, and a usable mic layout: <c>mic.toggle</c> on
/// <see cref="ToggleMicHotkey"/> and <c>mic.off</c> on <see cref="MuteMicHotkey"/>. It doubles
/// as the schema example a user edits for their own hotkeys. An existing file is never
/// rewritten by <see cref="EnsureFileExists"/>.
/// </summary>
public static class ConfigBootstrapper
{
    /// <summary>Hotkey in the default document that toggles the microphone.</summary>
    public const string ToggleMicHotkey = "Ctrl+Alt+M";

    /// <summary>Hotkey in the default document that always mutes the microphone.</summary>
    public const string MuteMicHotkey = "Ctrl+Alt+O";

    /// <summary>Action bound to <see cref="ToggleMicHotkey"/>.</summary>
    public const string ToggleMicAction = "mic.toggle";

    /// <summary>Action bound to <see cref="MuteMicHotkey"/>.</summary>
    public const string MuteMicAction = "mic.off";

    /// <summary>Upper bound on timestamp collisions when naming a backup file.</summary>
    private const int MaxBackupAttempts = 100;

    /// <summary>
    /// Ensures <paramref name="path"/> exists. Existing files are never rewritten.
    /// </summary>
    public static ConfigBootstrapResult EnsureFileExists(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Failed(path ?? string.Empty, "$", "config file path is required");
        }

        try
        {
            if (File.Exists(path))
            {
                return new ConfigBootstrapResult(ConfigBootstrapOutcome.Existing, path, Array.Empty<ConfigError>());
            }

            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Failed(path, "$", "config directory could not be created: " + exception.Message);
        }

        var save = ConfigWriter.Save(path, CreateDefault());
        return save.IsSuccess
            ? new ConfigBootstrapResult(ConfigBootstrapOutcome.Created, path, Array.Empty<ConfigError>())
            : new ConfigBootstrapResult(ConfigBootstrapOutcome.Failed, path, save.Errors);
    }

    /// <summary>
    /// Writes the built-in default document to <paramref name="path"/> and keeps the current
    /// file as a timestamped backup. The current file is never parsed, so this also works
    /// when it is invalid — which is the point: it is the way back from a broken config.
    /// </summary>
    public static ConfigRestoreResult RestoreDefaults(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return RestoreFailed(path ?? string.Empty, null, "$", "config file path is required");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            return RestoreFailed(path, null, "$", "config file path is not valid");
        }

        string? backupPath = null;
        try
        {
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // The backup must exist before the default replaces the file; if it cannot be
            // written, restoring is refused rather than discarding the user's config.
            if (File.Exists(fullPath))
            {
                var candidate = NextBackupPath(fullPath);
                File.Copy(fullPath, candidate, overwrite: false);
                backupPath = candidate;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return RestoreFailed(
                fullPath,
                backupPath,
                "$",
                "the current config could not be backed up: " + exception.Message);
        }

        var save = ConfigWriter.Save(fullPath, CreateDefault());
        return save.IsSuccess
            ? new ConfigRestoreResult(true, fullPath, backupPath, Array.Empty<ConfigError>())
            : new ConfigRestoreResult(false, fullPath, backupPath, save.Errors);
    }

    /// <summary>
    /// The default document: schema version 1, logging at <c>info</c>, panic on every device
    /// family, and the recommended mic layout. The two actions are declared explicitly so the
    /// file also serves as the schema example; built-in ids would load without declarations.
    /// </summary>
    public static ConfigDocument CreateDefault() =>
        new()
        {
            SchemaVersion = ConfigDocument.CurrentSchemaVersion,
            Settings = new ConfigSettings
            {
                Logging = new ConfigLogging { Level = ConfigLogLevel.Info },
                Autostart = false,
                Panic = new ConfigPanic(),
            },
            Actions = new[]
            {
                new ConfigAction
                {
                    Id = ToggleMicAction,
                    Type = ConfigActionType.Device,
                    Device = ConfigActionCatalog.AutoDevice,
                },
                new ConfigAction
                {
                    Id = MuteMicAction,
                    Type = ConfigActionType.Device,
                    Device = ConfigActionCatalog.AutoDevice,
                },
            },
            Triggers = new[]
            {
                new ConfigTrigger { Hotkey = ToggleMicHotkey, Action = ToggleMicAction },
                new ConfigTrigger { Hotkey = MuteMicHotkey, Action = MuteMicAction },
            },
        };

    /// <summary>
    /// Names the backup of <paramref name="fullPath"/> for the current local time. A second
    /// restore within the same second gets <c>-2</c>, <c>-3</c>, and so on.
    /// </summary>
    private static string NextBackupPath(string fullPath)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        for (var attempt = 1; attempt <= MaxBackupAttempts; attempt++)
        {
            var suffix = attempt == 1 ? string.Empty : "-" + attempt.ToString(CultureInfo.InvariantCulture);
            var candidate = fullPath + ".bak-" + stamp + suffix;
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException("no free backup file name for " + fullPath);
    }

    private static ConfigBootstrapResult Failed(string path, string errorPath, string message) =>
        new(ConfigBootstrapOutcome.Failed, path, new[] { new ConfigError(errorPath, message) });

    private static ConfigRestoreResult RestoreFailed(
        string path,
        string? backupPath,
        string errorPath,
        string message) =>
        new(false, path, backupPath, new[] { new ConfigError(errorPath, message) });
}
