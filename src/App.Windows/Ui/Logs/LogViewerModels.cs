using DeviceControl.Core.Logging;

namespace DeviceControl.App.Windows.Ui.Logs;

/// <summary>
/// A structured log entry paired with its source category and origin file metadata.
/// </summary>
public sealed record LoadedLogEntry
{
    /// <summary>Parsed structured log entry.</summary>
    public required LogEntry Entry { get; init; }

    /// <summary>Origin source label (<c>app</c> or <c>service</c>).</summary>
    public required string Source { get; init; }

    /// <summary>Full path to the log file from which this entry was read.</summary>
    public required string FilePath { get; init; }

    /// <summary>1-based line number within <see cref="FilePath"/>.</summary>
    public int LineNumber { get; init; }
}

/// <summary>
/// Result of reading local application and service logs.
/// </summary>
public sealed record LogReadResult
{
    /// <summary>Retained log entries sorted newest-first.</summary>
    public required IReadOnlyList<LoadedLogEntry> Entries { get; init; }

    /// <summary>Number of non-empty lines that could not be parsed as valid <see cref="LogEntry"/> JSON.</summary>
    public int MalformedLineCount { get; init; }

    /// <summary>Number of log files successfully opened and read.</summary>
    public int FilesReadCount { get; init; }

    /// <summary>Non-fatal warnings encountered while scanning or reading log files.</summary>
    public required IReadOnlyList<string> Warnings { get; init; }
}

/// <summary>
/// Controls how <see cref="LogFilterCriteria.Level"/> is matched against entries.
/// </summary>
public enum LogLevelFilterMode
{
    /// <summary>Matches entries whose level is greater than or equal to the selected level.</summary>
    Minimum = 0,

    /// <summary>Matches entries whose level equals the selected level.</summary>
    Exact = 1,
}

/// <summary>
/// Criteria applied by <see cref="LogFilter"/> to loaded log entries.
/// </summary>
public sealed record LogFilterCriteria
{
    /// <summary>Sentinel source filter value matching all sources.</summary>
    public const string AllSource = "All";

    /// <summary>Source label for user-session application logs.</summary>
    public const string AppSource = "app";

    /// <summary>Source label for Windows service logs.</summary>
    public const string ServiceSource = "service";

    /// <summary>Source filter (<c>All</c>, <c>app</c>, <c>service</c>, or null/empty for all).</summary>
    public string? Source { get; init; }

    /// <summary>Selected log level filter, or null to match all levels.</summary>
    public LogLevel? Level { get; init; }

    /// <summary>Whether <see cref="Level"/> acts as a minimum threshold or an exact match.</summary>
    public LogLevelFilterMode LevelMode { get; init; } = LogLevelFilterMode.Minimum;

    /// <summary>Case-insensitive substring matched against <see cref="LogEntry.ActionId"/>.</summary>
    public string? ActionId { get; init; }

    /// <summary>Case-insensitive substring matched against <see cref="LogEntry.Result"/>.</summary>
    public string? Result { get; init; }

    /// <summary>
    /// Case-insensitive substring matched against Event, Message, Detail, Failure, and Trigger.
    /// </summary>
    public string? SearchText { get; init; }
}

/// <summary>
/// Metadata manifest written to <c>manifest.json</c> inside an exported diagnostics bundle.
/// </summary>
public sealed record LogExportManifest
{
    /// <summary>UTC timestamp when the export bundle was created.</summary>
    public required DateTimeOffset GeneratedAtUtc { get; init; }

    /// <summary>Count of application log files included under <c>app-logs/</c>.</summary>
    public int AppLogFileCount { get; init; }

    /// <summary>Count of service log files included under <c>service-logs/</c>.</summary>
    public int ServiceLogFileCount { get; init; }

    /// <summary>True when a valid or best-effort sanitized configuration was written.</summary>
    public bool ConfigIncluded { get; init; }

    /// <summary>Non-fatal warnings recorded during bundle export.</summary>
    public required IReadOnlyList<string> Warnings { get; init; }
}

/// <summary>
/// Outcome of a local log bundle export operation.
/// </summary>
public sealed record LogExportResult
{
    /// <summary>Full local file or directory path of the created bundle.</summary>
    public required string OutputPath { get; init; }

    /// <summary>Manifest summarizing exported contents and warnings.</summary>
    public required LogExportManifest Manifest { get; init; }
}
