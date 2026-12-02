using System.Globalization;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Startup;

public enum ConfigBootstrapOutcome
{
    Existing,

    Created,

    Failed,
}

public sealed record ConfigBootstrapResult(
    ConfigBootstrapOutcome Outcome,
    string Path,
    IReadOnlyList<ConfigError> Errors)
{
    public bool HasFile => Outcome is ConfigBootstrapOutcome.Existing or ConfigBootstrapOutcome.Created;
}

public sealed record ConfigRestoreResult(
    bool Success,
    string Path,
    string? BackupPath,
    IReadOnlyList<ConfigError> Errors);

public static class ConfigBootstrapper
{
    public const string ToggleMicHotkey = "Ctrl+Alt+M";

    public const string MuteMicHotkey = "Ctrl+Alt+O";

    public const string ToggleMicAction = "mic.toggle";

    public const string MuteMicAction = "mic.off";

    private const int MaxBackupAttempts = 100;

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
