namespace DeviceControl.Core.Logging;

public interface ILogger
{
    LogLevel MinimumLevel { get; }

    bool IsEnabled(LogLevel level);

    void Log(LogEntry entry);

    void Log(LogLevel level, string message, string? eventName = null);

    void Trace(string message, string? eventName = null);

    void Debug(string message, string? eventName = null);

    void Info(string message, string? eventName = null);

    void Warning(string message, string? eventName = null);

    void Error(string message, string? eventName = null);

    void Flush();
}
