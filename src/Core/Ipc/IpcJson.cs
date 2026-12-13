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

    private static JsonSerializerOptions CreateOptions()
    {
        var options = JsonDefaults.CreateStrictOptions(camelCaseEnums: true);
        // Reject duplicated members instead of silently trusting the last value.
        options.AllowDuplicateProperties = false;
        options.MaxDepth = IpcProtocol.MaxJsonDepth;
        return options;
    }
}
