using DeviceControl.Core.Models;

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

public interface ILogSink : IDisposable
{
    void Write(LogEntry entry);

    void Flush();
}

public sealed record LogEntry
{
    public required DateTimeOffset Timestamp { get; init; }

    public required LogLevel Level { get; init; }

    public string? Event { get; init; }

    public string? ActionId { get; init; }

    public string? DeviceKey { get; init; }

    public string? Trigger { get; init; }

    public string? Layer { get; init; }

    public double? DurationMs { get; init; }

    public string? Result { get; init; }

    public string? Mechanism { get; init; }

    public string? Failure { get; init; }

    public string? Message { get; init; }

    public string? Detail { get; init; }
}

public enum LogLevel
{
    Trace = 0,

    Debug = 1,

    Information = 2,

    Warning = 3,

    Error = 4,

    Off = 5,
}

public static class LogLevels
{
    public static LogLevel FromConfig(ConfigLogLevel level) => level switch
    {
        ConfigLogLevel.Trace => LogLevel.Trace,
        ConfigLogLevel.Debug => LogLevel.Debug,
        ConfigLogLevel.Info => LogLevel.Information,
        ConfigLogLevel.Warn => LogLevel.Warning,
        ConfigLogLevel.Error => LogLevel.Error,
        ConfigLogLevel.Off => LogLevel.Off,
        _ => LogLevel.Information,
    };

    public static string ToWireName(LogLevel level) => level switch
    {
        LogLevel.Trace => "trace",
        LogLevel.Debug => "debug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warn",
        LogLevel.Error => "error",
        LogLevel.Off => "off",
        _ => throw new ArgumentOutOfRangeException(
            nameof(level),
            level,
            "Undefined log level; the wire name is only defined for the declared values."),
    };
}
