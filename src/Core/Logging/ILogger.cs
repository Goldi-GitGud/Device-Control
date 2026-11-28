namespace DeviceControl.Core.Logging;

/// <summary>
/// Minimal structured logger used by the app instead of Microsoft.Extensions.Logging,
/// which the project does not reference.
/// </summary>
public interface ILogger
{
    /// <summary>The current minimum level. Entries below it are dropped.</summary>
    LogLevel MinimumLevel { get; }

    /// <summary>True when an entry at <paramref name="level"/> would be written.</summary>
    bool IsEnabled(LogLevel level);

    /// <summary>Writes a fully populated entry when its level passes the filter.</summary>
    void Log(LogEntry entry);

    /// <summary>Writes a message-only entry when the level passes the filter.</summary>
    void Log(LogLevel level, string message, string? eventName = null);

    /// <summary>Writes a trace entry.</summary>
    void Trace(string message, string? eventName = null);

    /// <summary>Writes a debug entry.</summary>
    void Debug(string message, string? eventName = null);

    /// <summary>Writes an information entry.</summary>
    void Info(string message, string? eventName = null);

    /// <summary>Writes a warning entry.</summary>
    void Warning(string message, string? eventName = null);

    /// <summary>Writes an error entry.</summary>
    void Error(string message, string? eventName = null);

    /// <summary>Flushes the underlying sink.</summary>
    void Flush();
}
