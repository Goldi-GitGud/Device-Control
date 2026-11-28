namespace DeviceControl.Core.Logging;

/// <summary>
/// Level-filtering logger over an <see cref="ILogSink"/>.
/// </summary>
/// <remarks>
/// <see cref="MinimumLevel"/> is mutable and thread-safe so a successful configuration
/// reload can re-level the running logger without replacing its file. Logging is
/// best-effort: a sink that throws never breaks the caller.
/// </remarks>
public sealed class StructuredLogger : ILogger, IDisposable
{
    private readonly ILogSink _sink;
    private readonly TimeProvider _timeProvider;
    private int _minimumLevel;
    private int _disposed;

    /// <summary>Creates a logger. The default minimum level is <see cref="LogLevel.Information"/>.</summary>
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

    /// <summary>The sink entries are written to.</summary>
    public ILogSink Sink => _sink;

    /// <inheritdoc />
    public LogLevel MinimumLevel
    {
        get => (LogLevel)Volatile.Read(ref _minimumLevel);
        set => Volatile.Write(ref _minimumLevel, (int)value);
    }

    /// <inheritdoc />
    public bool IsEnabled(LogLevel level)
    {
        var minimum = MinimumLevel;
        return minimum != LogLevel.Off && level != LogLevel.Off && level >= minimum;
    }

    /// <inheritdoc />
    public void Log(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!IsEnabled(entry.Level))
        {
            return;
        }

        WriteQuietly(entry);
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
    public void Trace(string message, string? eventName = null)
        => Log(LogLevel.Trace, message, eventName);

    /// <inheritdoc />
    public void Debug(string message, string? eventName = null)
        => Log(LogLevel.Debug, message, eventName);

    /// <inheritdoc />
    public void Info(string message, string? eventName = null)
        => Log(LogLevel.Information, message, eventName);

    /// <inheritdoc />
    public void Warning(string message, string? eventName = null)
        => Log(LogLevel.Warning, message, eventName);

    /// <inheritdoc />
    public void Error(string message, string? eventName = null)
        => Log(LogLevel.Error, message, eventName);

    /// <inheritdoc />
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

    /// <summary>Flushes and disposes the sink. Safe to call more than once.</summary>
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
