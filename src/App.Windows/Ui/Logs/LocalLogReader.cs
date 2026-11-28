using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeviceControl.Core.Logging;

namespace DeviceControl.App.Windows.Ui.Logs;

/// <summary>
/// Reads structured JSON Lines log files (<c>*.log</c>, <c>*.jsonl</c>) from the application and
/// service log directories without failing on active file locks, missing directories, or corrupt lines.
/// </summary>
public sealed class LocalLogReader
{
    /// <summary>Default cap on retained entries returned to the UI.</summary>
    public const int DefaultMaxEntries = 2000;

    private static readonly JsonSerializerOptions ReadOptions = CreateReadOptions();

    /// <summary>Initializes a reader retaining up to <paramref name="maxEntries"/> newest entries.</summary>
    public LocalLogReader(int maxEntries = DefaultMaxEntries)
    {
        if (maxEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries), maxEntries, "Max entries must be positive.");
        }

        MaxEntries = maxEntries;
    }

    /// <summary>Maximum number of entries retained after sorting newest-first.</summary>
    public int MaxEntries { get; }

    /// <summary>Reads logs from <see cref="ISettingsHostServices.AppLogDirectory"/> and <see cref="ISettingsHostServices.ServiceLogDirectory"/>.</summary>
    public LogReadResult Read(ISettingsHostServices services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        return Read(services.AppLogDirectory, services.ServiceLogDirectory, cancellationToken);
    }

    /// <summary>Reads logs from explicit application and service log directories.</summary>
    public LogReadResult Read(
        string? appLogDirectory,
        string? serviceLogDirectory,
        CancellationToken cancellationToken = default)
    {
        var heap = new PriorityQueue<LoadedLogEntry, LoadedLogEntry>(
            Math.Min(MaxEntries, 256),
            OldestFirstComparer.Instance);
        var warnings = new List<string>();
        var malformedCount = 0;
        var filesReadCount = 0;

        ReadDirectory(
            appLogDirectory,
            LogFilterCriteria.AppSource,
            heap,
            MaxEntries,
            warnings,
            ref malformedCount,
            ref filesReadCount,
            cancellationToken);

        ReadDirectory(
            serviceLogDirectory,
            LogFilterCriteria.ServiceSource,
            heap,
            MaxEntries,
            warnings,
            ref malformedCount,
            ref filesReadCount,
            cancellationToken);

        var ordered = new LoadedLogEntry[heap.Count];
        for (var i = ordered.Length - 1; i >= 0; i--)
        {
            ordered[i] = heap.Dequeue();
        }

        return new LogReadResult
        {
            Entries = Array.AsReadOnly(ordered),
            MalformedLineCount = malformedCount,
            FilesReadCount = filesReadCount,
            Warnings = Array.AsReadOnly(warnings.ToArray()),
        };
    }

    /// <summary>Asynchronously reads logs off the UI thread.</summary>
    public Task<LogReadResult> ReadAsync(ISettingsHostServices services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        return Task.Run(() => Read(services, cancellationToken), cancellationToken);
    }

    internal static bool IsSupportedLogFile(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return string.Equals(extension, ".log", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".jsonl", StringComparison.OrdinalIgnoreCase);
    }

    private static void ReadDirectory(
        string? directoryPath,
        string source,
        PriorityQueue<LoadedLogEntry, LoadedLogEntry> heap,
        int maxEntries,
        List<string> warnings,
        ref int malformedCount,
        ref int filesReadCount,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return;
        }

        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(directoryPath)
                .Where(IsSupportedLogFile)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (IsIoOrAccessFailure(ex))
        {
            warnings.Add($"Could not enumerate {source} log directory '{directoryPath}': {ex.Message}");
            return;
        }

        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadFile(filePath, source, heap, maxEntries, warnings, ref malformedCount, ref filesReadCount, cancellationToken);
        }
    }

    private static void ReadFile(
        string filePath,
        string source,
        PriorityQueue<LoadedLogEntry, LoadedLogEntry> heap,
        int maxEntries,
        List<string> warnings,
        ref int malformedCount,
        ref int filesReadCount,
        CancellationToken cancellationToken)
    {
        try
        {
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

            filesReadCount++;
            var lineNumber = 0;

            while (reader.ReadLine() is { } line)
            {
                lineNumber++;
                if ((lineNumber & 0xFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                if (!TryDeserializeEntry(line, out var entry))
                {
                    malformedCount++;
                    continue;
                }

                EnqueueBounded(
                    heap,
                    new LoadedLogEntry
                    {
                        Entry = entry,
                        Source = source,
                        FilePath = filePath,
                        LineNumber = lineNumber,
                    },
                    maxEntries);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsIoOrAccessFailure(ex))
        {
            warnings.Add($"Could not read {source} log file '{Path.GetFileName(filePath)}': {ex.Message}");
        }
    }

    private static bool TryDeserializeEntry(string line, out LogEntry entry)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<LogEntry>(line, ReadOptions);
            if (parsed is null)
            {
                entry = null!;
                return false;
            }

            entry = parsed;
            return true;
        }
        catch (JsonException)
        {
            entry = null!;
            return false;
        }
        catch (NotSupportedException)
        {
            entry = null!;
            return false;
        }
    }

    private static int CompareNewestFirst(LoadedLogEntry left, LoadedLogEntry right)
    {
        var timestampComparison = right.Entry.Timestamp.CompareTo(left.Entry.Timestamp);
        if (timestampComparison != 0)
        {
            return timestampComparison;
        }

        var lineComparison = right.LineNumber.CompareTo(left.LineNumber);
        if (lineComparison != 0)
        {
            return lineComparison;
        }

        return string.CompareOrdinal(left.FilePath, right.FilePath);
    }

    private static void EnqueueBounded(
        PriorityQueue<LoadedLogEntry, LoadedLogEntry> heap,
        LoadedLogEntry candidate,
        int maxEntries)
    {
        if (heap.Count < maxEntries)
        {
            heap.Enqueue(candidate, candidate);
        }
        else if (CompareNewestFirst(candidate, heap.Peek()) < 0)
        {
            heap.DequeueEnqueue(candidate, candidate);
        }
    }

    private sealed class OldestFirstComparer : IComparer<LoadedLogEntry>
    {
        public static readonly OldestFirstComparer Instance = new();

        public int Compare(LoadedLogEntry? x, LoadedLogEntry? y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }

            if (x is null)
            {
                return -1;
            }

            if (y is null)
            {
                return 1;
            }

            return CompareNewestFirst(y, x);
        }
    }

    internal static bool IsIoOrAccessFailure(Exception ex)
        => ex is IOException
            or UnauthorizedAccessException
            or SecurityException
            or ArgumentException
            or NotSupportedException;

    private static JsonSerializerOptions CreateReadOptions()
    {
        // Reuse LogJson's camelCase/null rules while substituting a read-capable LogLevel
        // converter because Core's LogJson converter is deliberately write-only.
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = LogJson.Options.PropertyNamingPolicy,
            DefaultIgnoreCondition = LogJson.Options.DefaultIgnoreCondition,
            PropertyNameCaseInsensitive = false,
        };
        options.Converters.Add(new LogLevelReadConverter());
        return options;
    }

    private sealed class LogLevelReadConverter : JsonConverter<LogLevel>
    {
        public override LogLevel Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException("Log level must be a JSON string.");
            }

            var raw = reader.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                throw new JsonException("Log level cannot be empty.");
            }

            return raw.Trim().ToLowerInvariant() switch
            {
                "trace" => LogLevel.Trace,
                "debug" => LogLevel.Debug,
                "info" or "information" => LogLevel.Information,
                "warn" or "warning" => LogLevel.Warning,
                "error" => LogLevel.Error,
                "off" => LogLevel.Off,
                _ => throw new JsonException($"Unknown log level '{raw}'."),
            };
        }

        public override void Write(
            Utf8JsonWriter writer,
            LogLevel value,
            JsonSerializerOptions options)
            => writer.WriteStringValue(LogLevels.ToWireName(value));
    }
}
