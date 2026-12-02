using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace DeviceControl.Core.Ipc;

public static class IpcPayload
{
    public static bool TryRead<T>(
        JsonElement? payload,
        [NotNullWhen(true)] out T? value,
        [NotNullWhen(false)] out string? problem)
        where T : class
    {
        value = null;

        if (payload is not { } element)
        {
            problem = "The operation requires a payload.";
            return false;
        }

        try
        {
            value = element.Deserialize<T>(IpcJson.Options);
        }
        catch (JsonException exception)
        {
            problem = "The payload is not valid: " + exception.Message;
            return false;
        }
        catch (NotSupportedException)
        {
            problem = "The payload uses a JSON shape this build does not support.";
            return false;
        }

        if (value is null)
        {
            problem = "The payload must be a JSON object.";
            return false;
        }

        problem = null;
        return true;
    }
}
