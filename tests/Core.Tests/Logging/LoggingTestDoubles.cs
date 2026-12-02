using System.Collections.Concurrent;
using DeviceControl.Core.Logging;

namespace DeviceControl.Core.Tests.Logging;

internal sealed class RecordingLogSink : ILogSink
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => _entries.ToArray();

    public int FlushCount { get; private set; }

    public bool Disposed { get; private set; }

    public void Write(LogEntry entry) => _entries.Enqueue(entry);

    public void Flush() => FlushCount++;

    public void Dispose() => Disposed = true;
}

internal sealed class ThrowingLogSink : ILogSink
{
    public void Write(LogEntry entry) => throw new IOException("sink failure");

    public void Flush() => throw new IOException("sink failure");

    public void Dispose() => throw new IOException("sink failure");
}

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), "DeviceControl.M1-7." + Guid.NewGuid().ToString("N"));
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
            // Best effort: a leaked temp directory must not fail a test run.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }
}

internal static class LogEntries
{
    public static readonly DateTimeOffset FixedTimestamp =
        new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);

    public static LogEntry Entry(int index, int padding = 0)
        => new()
        {
            Timestamp = FixedTimestamp,
            Level = LogLevel.Information,
            Event = "action",
            ActionId = "mic.off",
            DeviceKey = "mic",
            Trigger = "hotkey",
            Layer = "L2Device",
            DurationMs = 1.5,
            Result = "Ok",
            Mechanism = "device-disable",
            Message = "entry-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + new string('x', padding),
        };
}
