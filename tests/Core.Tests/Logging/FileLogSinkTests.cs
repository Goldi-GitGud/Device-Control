using System.Text.Json;
using DeviceControl.Core.Logging;
using Xunit;

namespace DeviceControl.Core.Tests.Logging;

public sealed class FileLogSinkTests
{
    [Fact]
    public void WritesOneJsonObjectPerLineWithEveryRequiredField()
    {
        using var temp = new TempDirectory();
        using var sink = new FileLogSink(temp.Root, "app-test.log");

        sink.Write(new LogEntry
        {
            Timestamp = new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero),
            Level = LogLevel.Information,
            Event = "action",
            ActionId = "mic.off",
            DeviceKey = "mic",
            Trigger = "hotkey",
            Layer = "L2Device",
            DurationMs = 250,
            Result = "Ok",
            Mechanism = "device-disable",
            Message = "Microphone disabled",
        });
        sink.Flush();

        var line = Assert.Single(NonEmptyLines(sink.FilePath));
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;

        // The file shows local wall time with its offset, because a log is read against a
        // clock; the instant itself is unchanged (a reader still gets the exact time).
        var timestamp = root.GetProperty("timestamp").GetDateTimeOffset();
        Assert.Equal(new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero), timestamp);
        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(timestamp), timestamp.Offset);
        Assert.Equal("info", root.GetProperty("level").GetString());
        Assert.Equal("action", root.GetProperty("event").GetString());
        Assert.Equal("mic.off", root.GetProperty("actionId").GetString());
        Assert.Equal("mic", root.GetProperty("deviceKey").GetString());
        Assert.Equal("hotkey", root.GetProperty("trigger").GetString());
        Assert.Equal("L2Device", root.GetProperty("layer").GetString());
        Assert.Equal(250, root.GetProperty("durationMs").GetDouble());
        Assert.Equal("Ok", root.GetProperty("result").GetString());
        Assert.Equal("device-disable", root.GetProperty("mechanism").GetString());
        Assert.Equal("Microphone disabled", root.GetProperty("message").GetString());
        Assert.False(root.TryGetProperty("failure", out _));
    }

    [Fact]
    public void FlushesEveryLineSoAReaderSeesItImmediately()
    {
        using var temp = new TempDirectory();
        using var sink = new FileLogSink(temp.Root, "app-test.log");

        sink.Write(LogEntries.Entry(1));

        Assert.Contains("entry-1", ReadAllText(sink.FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void RotatesPastTheLimitRenamesTheOldFileAndKeepsOnlyTheConfiguredArchives()
    {
        using var temp = new TempDirectory();
        using var sink = new FileLogSink(temp.Root, "app-test.log", maxFileBytes: 600, maxRotatedFiles: 3);

        for (var index = 0; index < 40; index++)
        {
            sink.Write(LogEntries.Entry(index, padding: 100));
        }

        sink.Flush();

        Assert.True(File.Exists(sink.FilePath), "the current file must exist");
        Assert.True(File.Exists(sink.FilePath + ".1"), "the first archive must exist");
        Assert.True(File.Exists(sink.FilePath + ".3"), "the last configured archive must exist");
        Assert.False(File.Exists(sink.FilePath + ".4"), "archives past the limit must be deleted");

        var files = Directory.GetFiles(temp.Root, "app-test.log*");
        Assert.Equal(4, files.Length);
        Assert.True(new FileInfo(sink.FilePath).Length <= 600);

        // Rotation renames whole flushed lines; no half-written object may survive.
        foreach (var file in files)
        {
            foreach (var line in NonEmptyLines(file))
            {
                using var document = JsonDocument.Parse(line);
                Assert.Equal("action", document.RootElement.GetProperty("event").GetString());
            }
        }
    }

    [Fact]
    public void ConcurrentWritesProduceIntactLinesWithoutInterleaving()
    {
        using var temp = new TempDirectory();
        using var sink = new FileLogSink(temp.Root, "app-concurrent.log");
        const int count = 200;

        Parallel.For(0, count, index => sink.Write(LogEntries.Entry(index, padding: 200)));
        sink.Flush();

        var lines = NonEmptyLines(sink.FilePath);
        Assert.Equal(count, lines.Length);

        var messages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            using var document = JsonDocument.Parse(line);
            var message = document.RootElement.GetProperty("message").GetString();
            Assert.NotNull(message);
            messages.Add(message!);
        }

        Assert.Equal(count, messages.Count);
    }

    [Fact]
    public void UnwritableDirectoryRecordsTheFailureWithoutThrowing()
    {
        using var temp = new TempDirectory();
        var blocker = Path.Combine(temp.Root, "blocker");
        File.WriteAllText(blocker, "a file where the log directory should be");
        var unwritable = Path.Combine(blocker, "logs");

        var sink = new FileLogSink(unwritable, "app-test.log");

        // Neither construction nor writing may throw into the caller.
        sink.Write(LogEntries.Entry(1));
        sink.Flush();
        sink.Dispose();
        sink.Dispose();

        Assert.NotNull(sink.LastError);
        Assert.True(sink.FailedWriteCount > 0);
        Assert.False(File.Exists(Path.Combine(unwritable, "app-test.log")));
    }

    [Fact]
    public void WritesAfterDisposeAreIgnored()
    {
        using var temp = new TempDirectory();
        var sink = new FileLogSink(temp.Root, "app-test.log");
        sink.Write(LogEntries.Entry(1));

        sink.Dispose();
        sink.Write(LogEntries.Entry(2));

        var lines = NonEmptyLines(sink.FilePath);
        Assert.Single(lines);
        Assert.Contains("entry-1", lines[0], StringComparison.Ordinal);
    }

    private static string[] NonEmptyLines(string path)
        => ReadAllText(path)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .ToArray();

    private static string ReadAllText(string path)
    {
        // The sink keeps the file open for append; read with the same sharing mode.
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
