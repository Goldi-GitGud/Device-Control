using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DeviceControl.App.Windows.Ui.Logs;
using DeviceControl.Core.Config;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Logs;

public sealed class LocalLogExporterTests
{
    [Fact]
    public void ExportToZip_IncludesLogsManifestAndRedactedSanitizedConfig()
    {
        using var temp = new TempUiDirectory("log-exporter-zip");
        var appDir = temp.PathFor("app-logs");
        var serviceDir = temp.PathFor("service-logs");
        var configPath = temp.PathFor("config.json");
        var zipPath = temp.PathFor(Path.Combine("exports", "bundle.zip"));

        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(serviceDir);

        var appLogPath = Path.Combine(appDir, "app-42.log");
        var serviceLogPath = Path.Combine(serviceDir, "service.log");

        var appLine = LogJson.Serialize(new LogEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Level = LogLevel.Information,
            Event = "startup",
            Message = "Tray ready",
        });
        var serviceLine = LogJson.Serialize(new LogEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Level = LogLevel.Warning,
            Event = "restore",
            Message = "Restored devices",
        });

        File.WriteAllText(serviceLogPath, serviceLine + "\n", new UTF8Encoding(false));

        var config = new ConfigDocument
        {
            SchemaVersion = 1,
            Settings = new ConfigSettings
            {
                Autostart = true,
                Logging = new ConfigLogging { Level = ConfigLogLevel.Debug },
            },
            Actions = new[]
            {
                new ConfigAction
                {
                    Id = "launch.secret-tool",
                    Type = ConfigActionType.Launch,
                    Executable = @"C:\Users\alice.example\AppData\Local\Tools\runner.exe",
                    Arguments = new[] { "--api-key", "super-secret-value", @"C:\Users\alice.example\secret.txt" },
                },
                new ConfigAction
                {
                    Id = "audio.ding",
                    Type = ConfigActionType.Audio,
                    File = @"C:\Users\alice.example\Music\ding.wav",
                },
            },
        };

        var configJson = JsonSerializer.Serialize(config, ConfigJson.Options);
        File.WriteAllText(configPath, configJson, new UTF8Encoding(false));

        var services = new FakeSettingsHostServices
        {
            ConfigPath = configPath,
            AppLogDirectory = appDir,
            ServiceLogDirectory = serviceDir,
        };

        // Keep app log stream actively open to prove FileShare.ReadWrite | FileShare.Delete works on export.
        using var activeAppStream = new FileStream(
            appLogPath,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete);
        using (var writer = new StreamWriter(activeAppStream, new UTF8Encoding(false), leaveOpen: true))
        {
            writer.WriteLine(appLine);
            writer.Flush();
        }

        var exporter = new LocalLogExporter();
        var result = exporter.ExportToZip(services, zipPath);

        Assert.Equal(Path.GetFullPath(zipPath), result.OutputPath);
        Assert.True(File.Exists(zipPath));
        Assert.Equal(1, result.Manifest.AppLogFileCount);
        Assert.Equal(1, result.Manifest.ServiceLogFileCount);
        Assert.True(result.Manifest.ConfigIncluded);
        Assert.Empty(result.Manifest.Warnings);

        using var archive = ZipFile.OpenRead(zipPath);

        var appEntry = archive.GetEntry("app-logs/app-42.log");
        var serviceEntry = archive.GetEntry("service-logs/service.log");
        var manifestEntry = archive.GetEntry("manifest.json");
        var sanitizedConfigEntry = archive.GetEntry("config-sanitized.json");

        Assert.NotNull(appEntry);
        Assert.NotNull(serviceEntry);
        Assert.NotNull(manifestEntry);
        Assert.NotNull(sanitizedConfigEntry);

        Assert.Contains("Tray ready", ReadEntryText(appEntry!));
        Assert.Contains("Restored devices", ReadEntryText(serviceEntry!));

        var manifestText = ReadEntryText(manifestEntry!);
        using (var manifestDoc = JsonDocument.Parse(manifestText))
        {
            Assert.Equal(1, manifestDoc.RootElement.GetProperty("appLogFileCount").GetInt32());
            Assert.Equal(1, manifestDoc.RootElement.GetProperty("serviceLogFileCount").GetInt32());
            Assert.True(manifestDoc.RootElement.GetProperty("configIncluded").GetBoolean());
        }

        var sanitizedText = ReadEntryText(sanitizedConfigEntry!);
        Assert.DoesNotContain("super-secret-value", sanitizedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("--api-key", sanitizedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("alice.example", sanitizedText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<redacted>", sanitizedText, StringComparison.Ordinal);
        Assert.Contains("%USERPROFILE%", sanitizedText, StringComparison.Ordinal);

        var parsedSanitized = JsonSerializer.Deserialize<ConfigDocument>(sanitizedText, ConfigJson.Options);
        Assert.NotNull(parsedSanitized);
        var launchAction = Assert.Single(parsedSanitized!.Actions, a => a.Id == "launch.secret-tool");
        Assert.Equal(new[] { "<redacted>" }, launchAction.Arguments);
        Assert.Equal(@"%USERPROFILE%\AppData\Local\Tools\runner.exe", launchAction.Executable);
        var audioAction = Assert.Single(parsedSanitized.Actions, a => a.Id == "audio.ding");
        Assert.Equal(@"%USERPROFILE%\Music\ding.wav", audioAction.File);
    }

    [Fact]
    public void ExportToZip_FallsBackSafelyWhenConfigIsMissingOrUnparseable()
    {
        using var temp = new TempUiDirectory("log-exporter-fallback");
        var appDir = temp.PathFor("app-logs");
        Directory.CreateDirectory(appDir);

        var servicesMissing = new FakeSettingsHostServices
        {
            ConfigPath = temp.PathFor("does-not-exist.json"),
            AppLogDirectory = appDir,
            ServiceLogDirectory = temp.PathFor("missing-service"),
        };

        var exporter = new LocalLogExporter();
        var missingZip = temp.PathFor("missing-config.zip");
        var missingResult = exporter.ExportToZip(servicesMissing, missingZip);

        Assert.False(missingResult.Manifest.ConfigIncluded);
        Assert.NotEmpty(missingResult.Manifest.Warnings);
        using (var archive = ZipFile.OpenRead(missingZip))
        {
            var entry = archive.GetEntry("config-sanitized.json");
            Assert.NotNull(entry);
            var text = ReadEntryText(entry!);
            Assert.Contains("missing", text, StringComparison.OrdinalIgnoreCase);
        }

        // Now test completely unparseable config containing a secret that must NOT be leaked.
        var corruptConfigPath = temp.PathFor("corrupt-config.json");
        File.WriteAllText(corruptConfigPath, "{ invalid json \"secret-token-xyz\"", new UTF8Encoding(false));

        var servicesCorrupt = new FakeSettingsHostServices
        {
            ConfigPath = corruptConfigPath,
            AppLogDirectory = appDir,
            ServiceLogDirectory = temp.PathFor("missing-service"),
        };

        var corruptZip = temp.PathFor("corrupt-config.zip");
        var corruptResult = exporter.ExportToZip(servicesCorrupt, corruptZip);

        Assert.False(corruptResult.Manifest.ConfigIncluded);
        Assert.NotEmpty(corruptResult.Manifest.Warnings);
        using (var archive = ZipFile.OpenRead(corruptZip))
        {
            var entry = archive.GetEntry("config-sanitized.json");
            Assert.NotNull(entry);
            var text = ReadEntryText(entry!);
            Assert.DoesNotContain("secret-token-xyz", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("unparseable", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string ReadEntryText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
