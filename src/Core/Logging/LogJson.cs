using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceControl.Core.Logging;

/// <summary>
/// Formats a <see cref="LogEntry"/> as one JSON object per line (JSON Lines).
/// </summary>
/// <remarks>
/// Uses camelCase property names, omits nulls, and writes the level as a lowercase
/// string. No options are culture-sensitive, so the output is deterministic.
/// </remarks>
public static class LogJson
{
    /// <summary>Serializer settings shared by every sink.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>Serializes one entry without a trailing newline.</summary>
    /// <remarks>
    /// The timestamp is rendered in the machine's local time with its numeric offset. The
    /// instant is unchanged; the file just matches the clock a reader compares it with,
    /// instead of always reading as UTC two hours behind on a UTC+2 host.
    /// </remarks>
    public static string Serialize(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return JsonSerializer.Serialize(
            entry with { Timestamp = entry.Timestamp.ToLocalTime() },
            Options);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
        };

        options.Converters.Add(new LogLevelJsonConverter());
        return options;
    }

    /// <summary>
    /// Write-only level converter. Nothing in this build deserialises log entries, so reading a
    /// level is deliberately unsupported instead of carrying a second, untested mapping table.
    /// </summary>
    private sealed class LogLevelJsonConverter : JsonConverter<LogLevel>
    {
        public override LogLevel Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options)
            => throw new NotSupportedException(
                "Log entries are write-only; LogLevel cannot be deserialised.");

        public override void Write(
            Utf8JsonWriter writer,
            LogLevel value,
            JsonSerializerOptions options)
            => writer.WriteStringValue(LogLevels.ToWireName(value));
    }
}
