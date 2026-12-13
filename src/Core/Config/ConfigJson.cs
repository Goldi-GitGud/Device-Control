using System.Text.Json;

namespace DeviceControl.Core.Config;

public static class ConfigJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    // Hand-edited files stay readable: '+' is not escaped, non-ASCII stays literal, and '\n' endings are uniform.
    private static JsonSerializerOptions CreateOptions() =>
        JsonDefaults.CreateStrictOptions(
            writeIndented: true,
            relaxedEscaping: true,
            camelCaseEnums: true);
}
