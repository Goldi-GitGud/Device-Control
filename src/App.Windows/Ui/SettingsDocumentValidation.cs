using System.Text.Json;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui;

public static class SettingsDocumentValidation
{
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
