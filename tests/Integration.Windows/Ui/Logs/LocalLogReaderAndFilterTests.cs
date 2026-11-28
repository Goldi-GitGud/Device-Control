using System.Text;
using DeviceControl.App.Windows.Ui.Logs;
using DeviceControl.Core.Logging;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Logs;

public sealed class LocalLogReaderAndFilterTests
{
    [Fact]
    public void Read_ToleratesMalformedLinesBlankLinesAndMissingDirectoriesWithExactCounts()
    {
        using var temp = new TempUiDirectory("log-reader-malformed");
        var appDir = temp.PathFor("app-logs");
        var missingServiceDir = temp.PathFor("missing-service-logs");
        Directory.CreateDirectory(appDir);

        var t1 = new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddSeconds(15);

        var valid1 = LogJson.Serialize(new LogEntry
        {
            Timestamp = t1,
            Level = LogLevel.Information,
            Event = "startup",
            Message = "App started",
        });

        var valid2 = LogJson.Serialize(new LogEntry
        {
            Timestamp = t2,
            Level = LogLevel.Error,
            Event = "action",
            ActionId = "mic.off",
            Result = "Failed",
            Failure = "AccessDenied",
            Message = "Could not mute mic",
            Detail = "Endpoint busy",
            Trigger = "hotkey",
        });

        var lines = string.Join(
            "\n",
            new[]
            {
                valid1,
                "",
                "   ",
                "{not valid json",
                "{\"timestamp\":\"2026-05-01T10:00:05Z\",\"level\":\"unknown\"}",
                "null",
                "{\"event\":\"missing-required\"}",
                valid2,
                "{\"timestamp\":\"2026-05-01T10:00:20Z\",\"level\":\"info\"", // truncated partial line
            });

        File.WriteAllText(Path.Combine(appDir, "app-100.jsonl"), lines, new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(appDir, "ignored.txt"), "not a log file");

        var services = new FakeSettingsHostServices
        {
            AppLogDirectory = appDir,
            ServiceLogDirectory = missingServiceDir,
        };

        var reader = new LocalLogReader();
        var result = reader.Read(services);

        Assert.Equal(1, result.FilesReadCount);
        Assert.Equal(5, result.MalformedLineCount);
        Assert.Empty(result.Warnings);
        Assert.Equal(2, result.Entries.Count);

        // Sorted newest-first.
        Assert.Equal(t2, result.Entries[0].Entry.Timestamp);
        Assert.Equal("app", result.Entries[0].Source);
        Assert.Equal(t1, result.Entries[1].Entry.Timestamp);
    }

    [Fact]
    public void Read_ReadsActivelyHeldOpenLogStreamWithReadWriteShare()
    {
        using var temp = new TempUiDirectory("log-reader-active-stream");
        var appDir = temp.PathFor("app-logs");
        var serviceDir = temp.PathFor("service-logs");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(serviceDir);

        var activeAppLog = Path.Combine(appDir, "app-live.log");
        var activeServiceLog = Path.Combine(serviceDir, "service.log");

        var services = new FakeSettingsHostServices
        {
            AppLogDirectory = appDir,
            ServiceLogDirectory = serviceDir,
        };

        using var appStream = new FileStream(
            activeAppLog,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete);
        using var appWriter = new StreamWriter(appStream, new UTF8Encoding(false), leaveOpen: true);

        using var serviceStream = new FileStream(
            activeServiceLog,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete);
        using var serviceWriter = new StreamWriter(serviceStream, new UTF8Encoding(false), leaveOpen: true);

        var t1 = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddSeconds(5);

        appWriter.WriteLine(LogJson.Serialize(new LogEntry
        {
            Timestamp = t1,
            Level = LogLevel.Information,
            Event = "action",
            ActionId = "camera.off",
            Result = "Ok",
            Message = "Camera off",
        }));
        appWriter.Flush();

        serviceWriter.WriteLine(LogJson.Serialize(new LogEntry
        {
            Timestamp = t2,
            Level = LogLevel.Warning,
            Event = "restore",
            ActionId = "panic.all",
            Result = "Partial",
            Message = "Partial restore",
        }));
        serviceWriter.Flush();

        var reader = new LocalLogReader();
        var result = reader.Read(services);

        Assert.Equal(2, result.FilesReadCount);
        Assert.Equal(0, result.MalformedLineCount);
        Assert.Empty(result.Warnings);
        Assert.Equal(2, result.Entries.Count);
        Assert.Equal("service", result.Entries[0].Source);
        Assert.Equal("app", result.Entries[1].Source);
    }

    [Fact]
    public void Read_CapsRetainedEntriesToNewestMaxEntries()
    {
        using var temp = new TempUiDirectory("log-reader-cap");
        var appDir = temp.PathFor("app-logs");
        Directory.CreateDirectory(appDir);

        var baseTime = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var sb = new StringBuilder();
        for (var i = 0; i < 10; i++)
        {
            sb.AppendLine(LogJson.Serialize(new LogEntry
            {
                Timestamp = baseTime.AddSeconds(i),
                Level = LogLevel.Information,
                Message = $"Entry {i}",
            }));
        }

        File.WriteAllText(Path.Combine(appDir, "app.log"), sb.ToString(), new UTF8Encoding(false));

        var reader = new LocalLogReader(maxEntries: 3);
        var result = reader.Read(appDir, null);

        Assert.Equal(3, result.Entries.Count);
        Assert.Equal("Entry 9", result.Entries[0].Entry.Message);
        Assert.Equal("Entry 8", result.Entries[1].Entry.Message);
        Assert.Equal("Entry 7", result.Entries[2].Entry.Message);
    }

    [Fact]
    public void Read_RetainsExactNewestEntriesAndTieBreakOrderAcrossMultipleDirectories()
    {
        using var temp = new TempUiDirectory("log-reader-heap-tiebreak");
        var appDir = temp.PathFor("app-logs");
        var serviceDir = temp.PathFor("service-logs");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(serviceDir);

        var t0 = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

        var appLines = new[]
        {
            LogJson.Serialize(new LogEntry { Timestamp = t0.AddSeconds(1), Level = LogLevel.Information, Message = "app-t1-L1" }),
            LogJson.Serialize(new LogEntry { Timestamp = t0.AddSeconds(5), Level = LogLevel.Information, Message = "app-t5-L2" }),
            LogJson.Serialize(new LogEntry { Timestamp = t0.AddSeconds(5), Level = LogLevel.Information, Message = "app-t5-L3" }),
            LogJson.Serialize(new LogEntry { Timestamp = t0.AddSeconds(3), Level = LogLevel.Information, Message = "app-t3-L4" }),
        };
        var serviceLines = new[]
        {
            LogJson.Serialize(new LogEntry { Timestamp = t0.AddSeconds(2), Level = LogLevel.Information, Message = "svc-t2-L1" }),
            LogJson.Serialize(new LogEntry { Timestamp = t0.AddSeconds(5), Level = LogLevel.Information, Message = "svc-t5-L2" }),
            LogJson.Serialize(new LogEntry { Timestamp = t0.AddSeconds(6), Level = LogLevel.Information, Message = "svc-t6-L3" }),
            LogJson.Serialize(new LogEntry { Timestamp = t0.AddSeconds(4), Level = LogLevel.Information, Message = "svc-t4-L4" }),
        };

        var appLogPath = Path.Combine(appDir, "app.log");
        var svcLogPath = Path.Combine(serviceDir, "service.log");
        File.WriteAllLines(appLogPath, appLines, new UTF8Encoding(false));
        File.WriteAllLines(svcLogPath, serviceLines, new UTF8Encoding(false));

        var reader = new LocalLogReader(maxEntries: 5);
        var result = reader.Read(appDir, serviceDir);

        Assert.Equal(5, result.Entries.Count);
        Assert.Equal(
            new[]
            {
                "svc-t6-L3",
                "app-t5-L3",
                string.CompareOrdinal(appLogPath, svcLogPath) < 0 ? "app-t5-L2" : "svc-t5-L2",
                string.CompareOrdinal(appLogPath, svcLogPath) < 0 ? "svc-t5-L2" : "app-t5-L2",
                "svc-t4-L4",
            },
            result.Entries.Select(e => e.Entry.Message ?? string.Empty).ToArray());
    }

    [Fact]
    public void Filter_AppliesSourceMinimumAndExactLevelActionIdResultAndFreeText()
    {
        var baseTime = new DateTimeOffset(2026, 5, 1, 14, 0, 0, TimeSpan.Zero);
        var entries = new[]
        {
            new LoadedLogEntry
            {
                Source = "app",
                FilePath = "app.log",
                LineNumber = 1,
                Entry = new LogEntry
                {
                    Timestamp = baseTime,
                    Level = LogLevel.Debug,
                    Event = "repeat-guard",
                    ActionId = "mic.toggle",
                    Trigger = "hotkey",
                    Result = "Ok",
                    Message = "Suppressed duplicate hotkey",
                },
            },
            new LoadedLogEntry
            {
                Source = "app",
                FilePath = "app.log",
                LineNumber = 2,
                Entry = new LogEntry
                {
                    Timestamp = baseTime.AddSeconds(1),
                    Level = LogLevel.Warning,
                    Event = "action",
                    ActionId = "panic.all",
                    Trigger = "tray",
                    Result = "Partial",
                    Message = "Camera succeeded, bluetooth timed out",
                    Detail = "Bluetooth adapter busy",
                },
            },
            new LoadedLogEntry
            {
                Source = "service",
                FilePath = "service.log",
                LineNumber = 1,
                Entry = new LogEntry
                {
                    Timestamp = baseTime.AddSeconds(2),
                    Level = LogLevel.Error,
                    Event = "driver-fault",
                    ActionId = "wifi.off",
                    Trigger = "ipc",
                    Result = "Failed",
                    Failure = "AccessDenied",
                    Message = "Service lacked privilege",
                },
            },
        };

        // Source filter.
        var serviceOnly = LogFilter.Apply(entries, new LogFilterCriteria { Source = "service" });
        Assert.Single(serviceOnly);
        Assert.Equal("wifi.off", serviceOnly[0].Entry.ActionId);

        // Minimum level filter (Warning includes Warning + Error).
        var warnOrHigher = LogFilter.Apply(entries, new LogFilterCriteria
        {
            Level = LogLevel.Warning,
            LevelMode = LogLevelFilterMode.Minimum,
        });
        Assert.Equal(2, warnOrHigher.Count);

        // Exact level filter (Warning excludes Error).
        var warnExact = LogFilter.Apply(entries, new LogFilterCriteria
        {
            Level = LogLevel.Warning,
            LevelMode = LogLevelFilterMode.Exact,
        });
        Assert.Single(warnExact);
        Assert.Equal("panic.all", warnExact[0].Entry.ActionId);

        // Action ID substring (case-insensitive).
        var byAction = LogFilter.Apply(entries, new LogFilterCriteria { ActionId = "MIC" });
        Assert.Single(byAction);
        Assert.Equal("mic.toggle", byAction[0].Entry.ActionId);

        // Result substring (case-insensitive).
        var byResult = LogFilter.Apply(entries, new LogFilterCriteria { Result = "part" });
        Assert.Single(byResult);
        Assert.Equal("panic.all", byResult[0].Entry.ActionId);

        // SearchText across Event, Message, Detail, Failure, Trigger.
        Assert.Single(LogFilter.Apply(entries, new LogFilterCriteria { SearchText = "repeat-guard" }));
        Assert.Single(LogFilter.Apply(entries, new LogFilterCriteria { SearchText = "duplicate" }));
        Assert.Single(LogFilter.Apply(entries, new LogFilterCriteria { SearchText = "adapter busy" }));
        Assert.Single(LogFilter.Apply(entries, new LogFilterCriteria { SearchText = "accessdenied" }));
        Assert.Single(LogFilter.Apply(entries, new LogFilterCriteria { SearchText = "tray" }));
    }
}
