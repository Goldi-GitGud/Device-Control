using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class ConfigBootstrapperTests
{
    [Fact]
    public void MissingFileGetsAUsableDefaultThatLoadsCleanly()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "nested", "config.json");

            var result = ConfigBootstrapper.EnsureFileExists(path);

            Assert.Equal(ConfigBootstrapOutcome.Created, result.Outcome);
            Assert.True(result.HasFile);
            Assert.True(File.Exists(path));

            var loaded = ConfigLoader.LoadFile(path);
            Assert.True(loaded.IsSuccess, string.Join("; ", loaded.Errors));
            Assert.Equal(ConfigDocument.CurrentSchemaVersion, loaded.Config!.SchemaVersion);
            Assert.Equal(ConfigLogLevel.Info, loaded.Config.Settings.Logging.Level);
            Assert.False(loaded.Config.Settings.Autostart);
            Assert.Equal(ConfigPanic.DefaultIncludes, loaded.Config.Settings.Panic.Includes);

            // The default is the schema example users edit: declared actions, two triggers,
            // and the recommended toggle + off pair (never on + off + toggle together).
            Assert.Equal(2, loaded.Config.Actions.Count);
            Assert.Equal(2, loaded.Config.Triggers.Count);
            Assert.DoesNotContain(loaded.Config.Triggers, trigger => trigger.Action == "mic.on");
            Assert.Contains(
                loaded.Config.Triggers,
                trigger => trigger.Hotkey == "Ctrl+Alt+M" && trigger.Action == "mic.toggle");
            Assert.Contains(
                loaded.Config.Triggers,
                trigger => trigger.Hotkey == "Ctrl+Alt+O" && trigger.Action == "mic.off");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ExistingFileIsNeverRewritten()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            const string original = "{\"schemaVersion\":1,\"triggers\":[]}";
            File.WriteAllText(path, original);

            var result = ConfigBootstrapper.EnsureFileExists(path);

            Assert.Equal(ConfigBootstrapOutcome.Existing, result.Outcome);
            Assert.Equal(original, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RestoreDefaults_ReplacesTheFileAndKeepsATimestampedBackup()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            const string original = "{\"schemaVersion\":1,\"triggers\":[]}";
            File.WriteAllText(path, original);

            var result = ConfigBootstrapper.RestoreDefaults(path);

            Assert.True(result.Success);
            Assert.NotNull(result.BackupPath);
            Assert.Matches(@"config\.json\.bak-\d{8}-\d{6}$", result.BackupPath!);
            Assert.Equal(original, File.ReadAllText(result.BackupPath!));

            var loaded = ConfigLoader.LoadFile(path);
            Assert.True(loaded.IsSuccess, string.Join("; ", loaded.Errors));
            Assert.Equal(2, loaded.Config!.Triggers.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RestoreDefaults_RecoversFromAFileThatDoesNotParse()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            const string broken = "{ this is not json }";
            File.WriteAllText(path, broken);

            var result = ConfigBootstrapper.RestoreDefaults(path);

            // The point of the restore path: the current file is never parsed, so a config
            // the user broke cannot block the way back.
            Assert.True(result.Success);
            Assert.NotNull(result.BackupPath);
            Assert.Equal(broken, File.ReadAllText(result.BackupPath!));
            Assert.True(ConfigLoader.LoadFile(path).IsSuccess);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RestoreDefaults_WithNoFileCreatesOneWithoutABackup()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "nested", "config.json");

            var result = ConfigBootstrapper.RestoreDefaults(path);

            Assert.True(result.Success);
            Assert.Null(result.BackupPath);
            Assert.True(File.Exists(path));
            Assert.True(ConfigLoader.LoadFile(path).IsSuccess);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RestoreDefaults_KeepsBothBackupsWhenTheTimestampCollides()
    {
        var directory = NewTempDirectory();
        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, "first");
            var first = ConfigBootstrapper.RestoreDefaults(path);

            File.WriteAllText(path, "second");
            var second = ConfigBootstrapper.RestoreDefaults(path);

            Assert.True(first.Success);
            Assert.True(second.Success);
            Assert.NotEqual(first.BackupPath, second.BackupPath);
            Assert.Equal("first", File.ReadAllText(first.BackupPath!));
            Assert.Equal("second", File.ReadAllText(second.BackupPath!));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string NewTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "DeviceControl.M1-5." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
