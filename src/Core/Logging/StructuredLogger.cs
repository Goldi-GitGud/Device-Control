namespace DeviceControl.Core.Logging;

public sealed class StructuredLogger : ILogger, IDisposable
{
    private readonly ILogSink _sink;
    private readonly TimeProvider _timeProvider;
    private int _minimumLevel;
    private int _disposed;

    public StructuredLogger(
        ILogSink sink,
        LogLevel minimumLevel = LogLevel.Information,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(sink);

        _sink = sink;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _minimumLevel = (int)minimumLevel;
    }

    public ILogSink Sink => _sink;

    public LogLevel MinimumLevel
    {
        get => (LogLevel)Volatile.Read(ref _minimumLevel);
        set => Volatile.Write(ref _minimumLevel, (int)value);
    }

    public bool IsEnabled(LogLevel level)
    {
        var minimum = MinimumLevel;
        return minimum != LogLevel.Off && level != LogLevel.Off && level >= minimum;
    }

    public void Log(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!IsEnabled(entry.Level))
        {
            return;
        }

        WriteQuietly(entry);
    }

    public void Log(LogLevel level, string message, string? eventName = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!IsEnabled(level))
        {
            return;
        }

        WriteQuietly(new LogEntry
        {
            Timestamp = _timeProvider.GetUtcNow(),
            Level = level,
            Event = eventName,
            Message = message,
        });
    }

    public void Trace(string message, string? eventName = null)
        => Log(LogLevel.Trace, message, eventName);

    public void Debug(string message, string? eventName = null)
        => Log(LogLevel.Debug, message, eventName);

    public void Info(string message, string? eventName = null)
        => Log(LogLevel.Information, message, eventName);

    public void Warning(string message, string? eventName = null)
        => Log(LogLevel.Warning, message, eventName);

    public void Error(string message, string? eventName = null)
        => Log(LogLevel.Error, message, eventName);

    public void Flush()
    {
        try
        {
            _sink.Flush();
        }
        catch (Exception)
        {
            // Logging must not break the caller.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        Flush();

        try
        {
            _sink.Dispose();
        }
        catch (Exception)
        {
            // Logging must not break shutdown.
        }
    }

    private void WriteQuietly(LogEntry entry)
    {
        try
        {
            _sink.Write(entry);
        }
        catch (Exception)
        {
            // The sink contract says it never throws; a custom sink still must not break dispatch.
        }
    }
}
