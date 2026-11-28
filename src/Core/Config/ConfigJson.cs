using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceControl.Core.Config;

/// <summary>
/// The single <see cref="JsonSerializerOptions"/> instance used for configuration.
/// <para>
/// Unknown object members are rejected rather than silently ignored, so a typo in a
/// hand-edited file fails loudly. The loader additionally validates the JSON tree
/// itself so that every problem can be reported with its path in one pass.
/// </para>
/// </summary>
public static class ConfigJson
{
    /// <summary>Shared serializer options for load and save.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions() =>
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
            // Hand-edited files stay readable: '+' is not escaped and non-ASCII is emitted
            // as text ("Ctrl+Alt+M", "Mikrofon é"), not as \u002B / \u00E9.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            // One line ending everywhere; the writer appends the single trailing newline.
            NewLine = "\n",
            ReadCommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
            Converters =
            {
                new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            },
        };
}
