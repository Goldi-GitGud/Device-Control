using DeviceControl.Core.Logging;

namespace DeviceControl.App.Windows.Ui.Logs;

public sealed record LoadedLogEntry
{
    public required LogEntry Entry { get; init; }

    public required string Source { get; init; }

    public required string FilePath { get; init; }

    public int LineNumber { get; init; }
}

public sealed record LogReadResult
{
    public required IReadOnlyList<LoadedLogEntry> Entries { get; init; }

    public int MalformedLineCount { get; init; }

    public int FilesReadCount { get; init; }

    public required IReadOnlyList<string> Warnings { get; init; }
}

public enum LogLevelFilterMode
{
    Minimum = 0,

    Exact = 1,
}

public sealed record LogFilterCriteria
{
    public const string AllSource = "All";

    public const string AppSource = "app";

    public const string ServiceSource = "service";

    public string? Source { get; init; }

    public LogLevel? Level { get; init; }

    public LogLevelFilterMode LevelMode { get; init; } = LogLevelFilterMode.Minimum;

    public string? ActionId { get; init; }

    public string? Result { get; init; }

    public string? SearchText { get; init; }
}

public sealed record LogExportManifest
{
    public required DateTimeOffset GeneratedAtUtc { get; init; }

    public int AppLogFileCount { get; init; }

    public int ServiceLogFileCount { get; init; }

    public bool ConfigIncluded { get; init; }

    public required IReadOnlyList<string> Warnings { get; init; }
}

public sealed record LogExportResult
{
    public required string OutputPath { get; init; }

    public required LogExportManifest Manifest { get; init; }
}
