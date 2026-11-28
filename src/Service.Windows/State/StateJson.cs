using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace DeviceControl.Service.Windows.State;

/// <summary>
/// The single <see cref="JsonSerializerOptions"/> instance used for the state file.
/// </summary>
/// <remarks>
/// Deliberately the same posture as <c>ConfigJson</c>: unknown members are rejected so a
/// hand-edited or foreign file fails loudly instead of being half-read, and enum-shaped values
/// are strings so the file stays readable and diffable. The state file is written by one
/// component and read by the same component, so there is no compatibility pressure to be
/// lenient about unknown members; a newer schema is refused before this deserialiser runs.
/// </remarks>
public static class StateJson
{
    /// <summary>Shared serializer options for load and save.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions() =>
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            // A JSON null for a collection would otherwise become a null list and turn the
            // first foreach into a NullReferenceException far from the file.
            RespectNullableAnnotations = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
            // Device instance ids contain backslashes; relaxed escaping keeps the file close
            // to what a person would write by hand while still producing valid JSON.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            NewLine = "\n",
            ReadCommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
        };
}
