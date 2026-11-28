namespace DeviceControl.Core.Logging;

/// <summary>
/// Severity of a structured log entry, ordered from most verbose to most severe.
/// </summary>
/// <remarks>
/// The order is the filter order: an entry is written when its level is greater than or
/// equal to the configured minimum. <see cref="Off"/> is the highest value, so it disables
/// every level and never appears on a written line.
/// </remarks>
public enum LogLevel
{
    /// <summary>Very detailed diagnostic detail.</summary>
    Trace = 0,

    /// <summary>Diagnostic detail, including repeat-guard suppressions.</summary>
    Debug = 1,

    /// <summary>Normal operation. Successful actions and lifecycle events.</summary>
    Information = 2,

    /// <summary>A partial action outcome or a recoverable problem.</summary>
    Warning = 3,

    /// <summary>A failed action or a logging failure.</summary>
    Error = 4,

    /// <summary>Disables logging. Never written.</summary>
    Off = 5,
}
