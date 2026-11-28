using System.Text.Json;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui;

/// <summary>
/// Validates an in-memory <see cref="ConfigDocument"/> draft using the exact JSON round-trip
/// rules enforced by <see cref="ConfigWriter"/> and <see cref="ConfigLoader"/>.
/// </summary>
public static class SettingsDocumentValidation
{
    /// <summary>
    /// Serializes <paramref name="draft"/> with <see cref="ConfigJson.Options"/> and parses it
    /// through <see cref="ConfigLoader.Parse"/> so UI validation never drifts from disk load rules.
    /// </summary>
    public static ConfigLoadResult Validate(ConfigDocument draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        string json;
        try
        {
            json = JsonSerializer.Serialize(draft, ConfigJson.Options);
        }
        catch (Exception exception) when (exception is NotSupportedException or JsonException)
        {
            // ConfigLoadResult factories are internal to Core, so delegate to ConfigLoader.Parse
            // with an explicit invalid payload when serialization rejects an unsupported value.
            return ConfigLoader.Parse("null");
        }

        return ConfigLoader.Parse(json);
    }
}
