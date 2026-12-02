using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceControl.Core.Logging;

public static class LogJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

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
