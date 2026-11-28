using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceControl.Core.Ipc;

/// <summary>
/// The single <see cref="JsonSerializerOptions"/> instance used for the wire contract.
/// </summary>
/// <remarks>
/// <para>
/// Strictness is the point, not a preference: unknown members, comments, trailing commas,
/// duplicated properties, integer enum values, and deep nesting are all rejected. A protocol
/// that silently ignores a misspelled field is a protocol that misroutes a request.
/// </para>
/// <para>
/// Property names are case-sensitive camelCase. Unlike the configuration writer, the wire
/// format uses the default escaping, so control characters cannot appear literally in a frame.
/// </para>
/// </remarks>
public static class IpcJson
{
    /// <summary>Shared serializer options for encode and decode.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>
    /// Lenient subset used only to recover a correlation id from a frame that failed strict
    /// parsing, so the caller can match the error response to its request instead of waiting
    /// for a timeout.
    /// </summary>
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
