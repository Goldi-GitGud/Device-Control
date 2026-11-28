using DeviceControl.Core.Logging;

namespace DeviceControl.Integration.Windows.Ipc;

/// <summary>
/// Captures structured entries so a test can assert that a refusal was logged.
/// </summary>
internal sealed class RecordingLogger : ILogger
{
    private readonly List<LogEntry> _entries = [];
    private readonly object _gate = new();

    public LogLevel MinimumLevel => LogLevel.Trace;

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    public bool IsEnabled(LogLevel level) => level != LogLevel.Off;

    public void Log(LogEntry entry)
    {
        lock (_gate)
        {
            _entries.Add(entry);
        }
    }

    public void Log(LogLevel level, string message, string? eventName = null) =>
        Log(new LogEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Level = level,
            Event = eventName,
            Message = message,
        });

    public void Trace(string message, string? eventName = null) => Log(LogLevel.Trace, message, eventName);

    public void Debug(string message, string? eventName = null) => Log(LogLevel.Debug, message, eventName);

    public void Info(string message, string? eventName = null) => Log(LogLevel.Information, message, eventName);

    public void Warning(string message, string? eventName = null) => Log(LogLevel.Warning, message, eventName);

    public void Error(string message, string? eventName = null) => Log(LogLevel.Error, message, eventName);

    public void Flush()
    {
    }
}
