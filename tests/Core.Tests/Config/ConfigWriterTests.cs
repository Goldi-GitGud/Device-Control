using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Core.Tests.Config;

public sealed class ConfigWriterTests
{
    [Fact]
    public void Save_NewFile_CreatesDirectoryAndWritesLoadableConfig()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "nested", "config.json");

        var save = ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Debug));

        Assert.True(save.IsSuccess, Describe(save));
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".bak"));

        var directory = Path.GetDirectoryName(path)!;
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));

        var load = ConfigLoader.LoadFile(path);
        Assert.True(load.IsSuccess, Describe(load));
        Assert.Equal(ConfigLogLevel.Debug, load.Config!.Settings.Logging.Level);
    }

    [Fact]
    public void Save_SecondSave_KeepsPreviousFileAsBackup()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "config.json");

        Assert.True(ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Info)).IsSuccess);
        var firstText = File.ReadAllText(path);

        var save = ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Debug));

        Assert.True(save.IsSuccess, Describe(save));
        var backupPath = path + ".bak";
        Assert.True(File.Exists(backupPath));
        Assert.Equal(firstText, File.ReadAllText(backupPath));

        var load = ConfigLoader.LoadFile(path);
        Assert.True(load.IsSuccess, Describe(load));
        Assert.Equal(ConfigLogLevel.Debug, load.Config!.Settings.Logging.Level);
        Assert.Single(Directory.GetFiles(temp.Root, "*.bak"));
    }

    [Fact]
    public void Save_ThirdSave_ReplacesTheOnlyBackup()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "config.json");

        Assert.True(ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Info)).IsSuccess);
        Assert.True(ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Debug)).IsSuccess);
        var secondText = File.ReadAllText(path);

        Assert.True(ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Error)).IsSuccess);

        Assert.Equal(secondText, File.ReadAllText(path + ".bak"));
        Assert.Single(Directory.GetFiles(temp.Root, "*.bak"));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp"));
    }

    [Fact]
    public void Save_InvalidConfig_DoesNotTouchExistingFileOrBackup()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "config.json");

        Assert.True(ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Info)).IsSuccess);
        var originalText = File.ReadAllText(path);

        var invalid = CreateConfig(ConfigLogLevel.Info) with
        {
            Actions = new ConfigAction[]
            {
                new() { Id = "mic.off", Type = ConfigActionType.Device, Device = ConfigActionCatalog.AutoDevice },
                new() { Id = "mic.off", Type = ConfigActionType.Device, Device = ConfigActionCatalog.AutoDevice },
            },
            Triggers = Array.Empty<ConfigTrigger>(),
        };

        var save = ConfigWriter.Save(path, invalid);

        Assert.False(save.IsSuccess);
        Assert.Contains(
            save.Errors,
            error => error.Path == "$.actions[1].id" &&
                     error.Message.Contains("duplicate action id", StringComparison.Ordinal));
        Assert.Equal(originalText, File.ReadAllText(path));
        Assert.False(File.Exists(path + ".bak"));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp"));
    }

    [Fact]
    public void Save_InvalidConfig_DoesNotCreateFileOrDirectory()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "not-created", "config.json");
        var invalid = CreateConfig(ConfigLogLevel.Info) with
        {
            Triggers = new ConfigTrigger[]
            {
                new() { Hotkey = string.Empty, Action = "mic.off" },
            },
        };

        var save = ConfigWriter.Save(path, invalid);

        Assert.False(save.IsSuccess);
        Assert.Contains(save.Errors, error => error.Path == "$.triggers[0].hotkey");
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public void Save_RoundTripsEveryActionShape()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "config.json");
        var original = new ConfigDocument
        {
            SchemaVersion = ConfigDocument.CurrentSchemaVersion,
            Settings = new ConfigSettings
            {
                Logging = new ConfigLogging { Level = ConfigLogLevel.Warn },
                Autostart = true,
                Panic = new ConfigPanic
                {
                    Includes = new[] { ConfigPanicCategory.Camera, ConfigPanicCategory.Wifi },
                },
            },
            Actions = new ConfigAction[]
            {
                new() { Id = "mic.toggle", Type = ConfigActionType.Device, Device = "Studio Microphone" },
                new() { Id = "panic.all", Type = ConfigActionType.Panic },
                new()
                {
                    Id = "launch.obs",
                    Type = ConfigActionType.Launch,
                    Executable = @"C:\Tools\obs64.exe",
                    Arguments = new[] { "--startrecording", "--minimize-to-tray" },
                },
                new()
                {
                    Id = "audio.alert",
                    Type = ConfigActionType.Audio,
                    File = @"C:\Sounds\alert.wav",
                },
            },
            Triggers = new ConfigTrigger[]
            {
                new() { Hotkey = "Ctrl+Alt+M", Action = "mic.toggle" },
                new() { Hotkey = "Ctrl+Shift+O", Action = "launch.obs" },
            },
        };

        var save = ConfigWriter.Save(path, original);
        Assert.True(save.IsSuccess, Describe(save));

        var load = ConfigLoader.LoadFile(path);
        Assert.True(load.IsSuccess, Describe(load));
        var loaded = load.Config!;

        Assert.Equal(ConfigDocument.CurrentSchemaVersion, loaded.SchemaVersion);
        Assert.Equal(ConfigLogLevel.Warn, loaded.Settings.Logging.Level);
        Assert.True(loaded.Settings.Autostart);
        Assert.Equal(
            new[] { ConfigPanicCategory.Camera, ConfigPanicCategory.Wifi },
            loaded.Settings.Panic.Includes.ToArray());

        Assert.Equal(4, loaded.Actions.Count);

        var mic = loaded.Actions[0];
        Assert.Equal("mic.toggle", mic.Id);
        Assert.Equal(ConfigActionType.Device, mic.Type);
        Assert.Equal("Studio Microphone", mic.Device);

        var panic = loaded.Actions[1];
        Assert.Equal("panic.all", panic.Id);
        Assert.Equal(ConfigActionType.Panic, panic.Type);

        var launch = loaded.Actions[2];
        Assert.Equal("launch.obs", launch.Id);
        Assert.Equal(ConfigActionType.Launch, launch.Type);
        Assert.Equal(@"C:\Tools\obs64.exe", launch.Executable);
        Assert.Equal(new[] { "--startrecording", "--minimize-to-tray" }, launch.Arguments!.ToArray());
        Assert.Null(launch.Device);

        var audio = loaded.Actions[3];
        Assert.Equal("audio.alert", audio.Id);
        Assert.Equal(ConfigActionType.Audio, audio.Type);
        Assert.Equal(@"C:\Sounds\alert.wav", audio.File);
        Assert.Null(audio.Executable);

        Assert.Equal(2, loaded.Triggers.Count);
        Assert.Equal("Ctrl+Alt+M", loaded.Triggers[0].Hotkey);
        Assert.Equal("launch.obs", loaded.Triggers[1].Action);
    }

    [Fact]
    public void Save_TrimsHotkeyWhitespace()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "config.json");
        var config = CreateConfig(ConfigLogLevel.Info) with
        {
            Triggers = new ConfigTrigger[]
            {
                new() { Hotkey = "  Ctrl+Alt+M  ", Action = "mic.off" },
            },
        };

        Assert.True(ConfigWriter.Save(path, config).IsSuccess);

        var load = ConfigLoader.LoadFile(path);
        Assert.True(load.IsSuccess, Describe(load));
        Assert.Equal("Ctrl+Alt+M", load.Config!.Triggers[0].Hotkey);
    }

    [Fact]
    public void Save_EmptyPath_ReturnsDocumentError()
    {
        var result = ConfigWriter.Save(" ", CreateConfig(ConfigLogLevel.Info));

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$", error.Path);
        Assert.Contains("path is required", error.Message);
    }

    [Fact]
    public void Save_NullConfig_ReturnsDocumentError()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "config.json");

        var result = ConfigWriter.Save(path, null!);

        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Errors);
        Assert.Equal("$", error.Path);
        Assert.Contains("configuration is required", error.Message);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Save_WritesPlusAndNonAsciiLiterallyAndReloadsTheSameModel()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "config.json");
        var config = CreateConfig(ConfigLogLevel.Info) with
        {
            Actions = new ConfigAction[]
            {
                new() { Id = "mic.off", Type = ConfigActionType.Device, Device = "Mikrofon é" },
            },
            Triggers = new ConfigTrigger[]
            {
                new() { Hotkey = "Ctrl+Alt+M", Action = "mic.off" },
            },
        };

        var save = ConfigWriter.Save(path, config);
        Assert.True(save.IsSuccess, Describe(save));

        var text = File.ReadAllText(path);
        Assert.Contains("Ctrl+Alt+M", text, StringComparison.Ordinal);
        Assert.Contains("Mikrofon é", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u002B", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\\u00E9", text, StringComparison.OrdinalIgnoreCase);

        var load = ConfigLoader.LoadFile(path);
        Assert.True(load.IsSuccess, Describe(load));
        Assert.Equal("Ctrl+Alt+M", load.Config!.Triggers[0].Hotkey);
        Assert.Equal("Mikrofon é", load.Config!.Actions[0].Device);
    }

    [Fact]
    public void Save_ReadOnlyBackup_IsClearedAndReplacedOnEverySave()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "config.json");
        var backupPath = path + ".bak";

        Assert.True(ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Info)).IsSuccess);
        Assert.True(ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Debug)).IsSuccess);
        var beforeBackupChange = File.ReadAllText(path);

        File.SetAttributes(backupPath, File.GetAttributes(backupPath) | FileAttributes.ReadOnly);

        try
        {
            var first = ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Error));
            Assert.True(first.IsSuccess, Describe(first));
            Assert.Equal(beforeBackupChange, File.ReadAllText(backupPath));

            var secondText = File.ReadAllText(path);
            var second = ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Warn));
            Assert.True(second.IsSuccess, Describe(second));
            Assert.Equal(secondText, File.ReadAllText(backupPath));

            var load = ConfigLoader.LoadFile(path);
            Assert.True(load.IsSuccess, Describe(load));
            Assert.Equal(ConfigLogLevel.Warn, load.Config!.Settings.Logging.Level);
        }
        finally
        {
            if (File.Exists(backupPath))
            {
                File.SetAttributes(backupPath, FileAttributes.Normal);
            }
        }
    }

    [Fact]
    public void Save_WritesOnlyLfAndExactlyOneTrailingNewline()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "config.json");

        var save = ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Info));
        Assert.True(save.IsSuccess, Describe(save));

        var bytes = File.ReadAllBytes(path);
        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.Equal((byte)'\n', bytes[^1]);
        Assert.NotEqual((byte)'\n', bytes[^2]);
        Assert.NotEqual((byte)'\r', bytes[^2]);
    }

    [Fact]
    public void Save_CleansUpStaleOrphanTemporaryFilesOlderThanFiveMinutes_PreservesRecentTempFiles()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "config.json");
        var staleTempPath = Path.Combine(temp.Root, ".config.json.stale1234.tmp");
        var recentTempPath = Path.Combine(temp.Root, ".config.json.recent5678.tmp");

        File.WriteAllText(staleTempPath, "{stale}");
        File.WriteAllText(recentTempPath, "{recent}");
        File.SetLastWriteTimeUtc(staleTempPath, DateTime.UtcNow.AddMinutes(-10));
        File.SetLastWriteTimeUtc(recentTempPath, DateTime.UtcNow.AddSeconds(-30));

        var save = ConfigWriter.Save(path, CreateConfig(ConfigLogLevel.Info));
        Assert.True(save.IsSuccess, Describe(save));

        Assert.False(File.Exists(staleTempPath));
        Assert.True(File.Exists(recentTempPath));
    }

    private static ConfigDocument CreateConfig(ConfigLogLevel level) =>
        new()
        {
            SchemaVersion = ConfigDocument.CurrentSchemaVersion,
            Settings = new ConfigSettings
            {
                Logging = new ConfigLogging { Level = level },
                Autostart = false,
                Panic = new ConfigPanic { Includes = ConfigPanic.DefaultIncludes },
            },
            Actions = new ConfigAction[]
            {
                new() { Id = "mic.off", Type = ConfigActionType.Device, Device = ConfigActionCatalog.AutoDevice },
                new()
                {
                    Id = "launch.notepad",
                    Type = ConfigActionType.Launch,
                    Executable = @"C:\Windows\System32\notepad.exe",
                    Arguments = new[] { "/?" },
                },
            },
            Triggers = new ConfigTrigger[]
            {
                new() { Hotkey = "Ctrl+Alt+M", Action = "mic.off" },
            },
        };

    private static string Describe(ConfigSaveResult result) =>
        string.Join(Environment.NewLine, result.Errors.Select(error => error.ToString()));

    private static string Describe(ConfigLoadResult result) =>
        string.Join(Environment.NewLine, result.Errors.Select(error => error.ToString()));

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "device-control-core-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort cleanup.
            }
            catch (UnauthorizedAccessException)
            {
                // Best effort cleanup.
            }
        }
    }
}
