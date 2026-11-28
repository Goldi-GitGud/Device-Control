using DeviceControl.Core.Models;

namespace DeviceControl.Core.Logging;

/// <summary>
/// Maps the configuration enum to the logging enum and to the lowercase names used on
/// the wire: <c>trace</c>, <c>debug</c>, <c>info</c>, <c>warn</c>, <c>error</c>, <c>off</c>.
/// </summary>
public static class LogLevels
{
    /// <summary>Converts a configured verbosity to a filter level.</summary>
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

    /// <summary>The lowercase wire name written to the <c>level</c> field.</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="level"/> is not one of the defined <see cref="LogLevel"/> values.
    /// </exception>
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
