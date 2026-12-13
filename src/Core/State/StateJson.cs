using System.Text.Json;

namespace DeviceControl.Core.State;

public static class StateJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = JsonDefaults.CreateStrictOptions(
            writeIndented: true,
            relaxedEscaping: true);
        // Reject JSON null for collection properties before consumers iterate them.
        options.RespectNullableAnnotations = true;
        return options;
    }
}
