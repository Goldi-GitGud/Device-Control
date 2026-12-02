using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceControl.Core.Ipc;

public static class IpcJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    internal static JsonSerializerOptions ProbeOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        MaxDepth = IpcProtocol.MaxJsonDepth,
    };

    private static JsonSerializerOptions CreateOptions() =>
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            // A duplicated member is an ambiguity, not a convenience: which of the two
            // "operation" values did the sender mean? Reject it instead of trusting the last.
            AllowDuplicateProperties = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
            MaxDepth = IpcProtocol.MaxJsonDepth,
            Converters =
            {
                new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            },
        };
}
