using System.IO.Compression;
using System.Text;
using System.Windows.Forms;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.Logs;
using DeviceControl.Core.Config;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Logs;

public sealed class LogsPageTests
{
    [Fact]
    public void LogsPage_MetadataAndConfigLogLevelRoundTripPreserveNonLoggingSettings()
    {
        StaTestRunner.Run(() =>
        {
            var initialDocument = new ConfigDocument
            {
                SchemaVersion = 1,
                Settings = new ConfigSettings
                {
                    Autostart = true,
                    Logging = new ConfigLogging { Level = ConfigLogLevel.Warn },
                    Panic = new ConfigPanic
                    {
                        Includes = new[] { ConfigPanicCategory.Mic, ConfigPanicCategory.Camera },
                    },
                },
                Actions = new[]
                {
                    new ConfigAction
                    {
                        Id = "launch.notes",
                        Type = ConfigActionType.Launch,
                        Executable = @"C:\Windows\System32\notepad.exe",
                    },
                },
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+N", Action = "launch.notes" },
                },
            };

            var services = new FakeSettingsHostServices
            {
                LoadResultToReturn = ConfigLoader.Parse(
                    System.Text.Json.JsonSerializer.Serialize(initialDocument, ConfigJson.Options)),
            };

            using var logsPage = new LogsPage(services, () => null);
            using var controller = new SettingsSessionController(services, new ISettingsPage[] { logsPage });

            Assert.Equal("logs", logsPage.PageId);
            Assert.Equal("Logs", logsPage.Title);
            Assert.Equal(50, logsPage.SortOrder);
            Assert.Equal(AutoScaleMode.Dpi, logsPage.AutoScaleMode);

            controller.Load();

            Assert.False(logsPage.IsDirty);
            Assert.False(controller.HasUnsavedChanges);
            Assert.Equal(ConfigLogLevel.Warn, logsPage.SelectedConfigLogLevel);

            var levelCombo = FindControl<ComboBox>(logsPage, c => c.AccessibleName == "Config log level");
            Assert.NotNull(levelCombo);
            levelCombo!.SelectedItem = ConfigLogLevel.Debug;

            Assert.True(logsPage.IsDirty);
            Assert.True(controller.HasUnsavedChanges);

            var outcome = controller.Apply();
            Assert.True(outcome.IsSuccess);
            Assert.False(logsPage.IsDirty);
            Assert.False(controller.HasUnsavedChanges);

            var saved = services.LastSavedDraft;
            Assert.NotNull(saved);
            Assert.Equal(ConfigLogLevel.Debug, saved!.Settings.Logging.Level);
            Assert.True(saved.Settings.Autostart);
            Assert.Equal(
                new[] { ConfigPanicCategory.Mic, ConfigPanicCategory.Camera },
                saved.Settings.Panic.Includes);
            Assert.Single(saved.Actions);
            Assert.Single(saved.Triggers);
        });
    }

    [Fact]
    public void LogsPage_RefreshFiltersAndExportWorkWithoutModalDialogs()
    {
        StaTestRunner.Run(() =>
        {
            using var temp = new TempUiDirectory("logs-page-ui");
            var appDir = temp.PathFor("app-logs");
            var serviceDir = temp.PathFor("service-logs");
            var configPath = temp.PathFor("config.json");
            var exportZipPath = temp.PathFor("ui-export.zip");

            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(serviceDir);

            File.WriteAllText(
                configPath,
                "{\"schemaVersion\":1,\"settings\":{\"logging\":{\"level\":\"info\"}}}",
                new UTF8Encoding(false));

            var t1 = new DateTimeOffset(2026, 5, 1, 15, 0, 0, TimeSpan.Zero);
            var t2 = t1.AddSeconds(10);

            File.WriteAllText(
                Path.Combine(appDir, "app.log"),
                LogJson.Serialize(new LogEntry
                {
                    Timestamp = t1,
                    Level = LogLevel.Information,
                    Event = "action",
                    ActionId = "mic.off",
                    Result = "Ok",
                    Message = "Mic muted",
                }) + "\n",
                new UTF8Encoding(false));

            File.WriteAllText(
                Path.Combine(serviceDir, "service.log"),
                LogJson.Serialize(new LogEntry
                {
                    Timestamp = t2,
                    Level = LogLevel.Error,
                    Event = "restore",
                    ActionId = "wifi.off",
                    Result = "Failed",
                    Failure = "PermissionDenied",
                    Detail = "Service adapter failure",
                    Message = "Restore failed",
                }) + "\n",
                new UTF8Encoding(false));

            var services = new FakeSettingsHostServices
            {
                ConfigPath = configPath,
                AppLogDirectory = appDir,
                ServiceLogDirectory = serviceDir,
            };

            using var logsPage = new LogsPage(services, () => exportZipPath);

            PumpUntilCompleted(logsPage.RefreshAsync());

            var grid = FindControl<DataGridView>(logsPage, c => c.AccessibleName == "Log entries")!;
            var detailBox = FindControl<TextBox>(logsPage, c => c.AccessibleName == "Log entry detail")!;
            var statusLabel = FindControl<Label>(logsPage, c => c.AccessibleName == "Logs status")!;

            Assert.Equal(2, logsPage.AllEntries.Count);
            Assert.Equal(2, grid.Rows.Count);
            Assert.Contains("Service adapter failure", detailBox.Text, StringComparison.Ordinal);

            // Filter by source -> app only.
            var sourceCombo = FindControl<ComboBox>(logsPage, c => c.AccessibleName == "Source filter")!;
            sourceCombo.SelectedItem = "app";
            Assert.Single(logsPage.FilteredEntries);
            Assert.Equal(1, grid.Rows.Count);
            Assert.Contains("Mic muted", detailBox.Text, StringComparison.Ordinal);

            // Clear filters restores both.
            var clearButton = FindControl<Button>(logsPage, c => c.AccessibleName == "Clear filters")!;
            clearButton.PerformClick();
            Assert.Equal(2, grid.Rows.Count);

            // Search text filter.
            var searchBox = FindControl<TextBox>(logsPage, c => c.AccessibleName == "Search logs")!;
            searchBox.Text = "PermissionDenied";
            Assert.Single(logsPage.FilteredEntries);
            Assert.Equal("wifi.off", logsPage.FilteredEntries[0].Entry.ActionId);

            // Export via delegate (no modal SaveFileDialog).
            var exportResult = PumpUntilCompleted(logsPage.ExportBundleAsync());
            Assert.NotNull(exportResult);
            Assert.True(File.Exists(exportZipPath));
            Assert.Equal(Path.GetFullPath(exportZipPath), logsPage.LastExportPath);
            Assert.Contains(exportZipPath, statusLabel.Text, StringComparison.OrdinalIgnoreCase);

            using var archive = ZipFile.OpenRead(exportZipPath);
            Assert.NotNull(archive.GetEntry("manifest.json"));
            Assert.NotNull(archive.GetEntry("config-sanitized.json"));
            Assert.NotNull(archive.GetEntry("app-logs/app.log"));
            Assert.NotNull(archive.GetEntry("service-logs/service.log"));
        });
    }

    [Fact]
    public void LogsPage_CancelledExportDelegateLeavesNoFile()
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices();
            using var logsPage = new LogsPage(services, () => null);

            var result = PumpUntilCompleted(logsPage.ExportBundleAsync());

            Assert.Null(result);
            Assert.Null(logsPage.LastExportResult);
        });
    }

    [Fact]
    public void LogsPage_OnNavigatedFromAndDispose_CancelPendingRefreshCleanly()
    {
        StaTestRunner.Run(() =>
        {
            using var temp = new TempUiDirectory("logs-page-cancel");
            var appDir = temp.PathFor("app-logs");
            Directory.CreateDirectory(appDir);

            var sb = new StringBuilder();
            var baseTime = DateTimeOffset.UtcNow;
            for (var i = 0; i < 500; i++)
            {
                sb.AppendLine(LogJson.Serialize(new LogEntry
                {
                    Timestamp = baseTime.AddMilliseconds(i),
                    Level = LogLevel.Information,
                    Message = $"Line {i}",
                }));
            }

            File.WriteAllText(Path.Combine(appDir, "app.log"), sb.ToString(), new UTF8Encoding(false));

            var services = new FakeSettingsHostServices
            {
                AppLogDirectory = appDir,
                ServiceLogDirectory = temp.PathFor("missing-service"),
            };

            using var logsPage = new LogsPage(services, () => null);
            var refreshTask = logsPage.RefreshAsync();
            logsPage.OnNavigatedFrom();
            PumpUntilCompleted(refreshTask);

            // Second refresh cancelled by Dispose should also complete without throwing.
            var secondTask = logsPage.RefreshAsync();
            logsPage.Dispose();
            PumpUntilCompleted(secondTask);
        });
    }

    [Fact]
    public void FormatLayerDisplay_MapsKnownLayersAndPreservesUnknown()
    {
        Assert.Equal("Software / OS", LogsPage.FormatLayerDisplay("L1OperatingSystem"));
        Assert.Equal("Hardware disable", LogsPage.FormatLayerDisplay("L2Device"));
        Assert.Equal("User session", LogsPage.FormatLayerDisplay("UserSession"));
        Assert.Equal("CustomLayer", LogsPage.FormatLayerDisplay("CustomLayer"));
        Assert.Equal(string.Empty, LogsPage.FormatLayerDisplay(null));
        Assert.Equal(string.Empty, LogsPage.FormatLayerDisplay(string.Empty));
    }

    private static T? FindControl<T>(Control root, Func<T, bool> predicate) where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T typed && predicate(typed))
            {
                return typed;
            }

            var nested = FindControl(child, predicate);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static void PumpUntilCompleted(Task task, int timeoutMs = 10000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!task.IsCompleted)
        {
            Application.DoEvents();
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Timed out waiting for WinForms async task.");
            }

            Thread.Sleep(10);
        }

        Application.DoEvents();
        task.GetAwaiter().GetResult();
    }

    private static T PumpUntilCompleted<T>(Task<T> task, int timeoutMs = 10000)
    {
        PumpUntilCompleted((Task)task, timeoutMs);
        return task.GetAwaiter().GetResult();
    }
}
