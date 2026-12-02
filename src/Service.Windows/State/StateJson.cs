using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace DeviceControl.Service.Windows.State;

public static class StateJson
{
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
