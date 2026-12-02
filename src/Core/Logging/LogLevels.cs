using DeviceControl.Core.Models;

namespace DeviceControl.Core.Logging;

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
