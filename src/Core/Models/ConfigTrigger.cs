namespace DeviceControl.Core.Models;

public sealed record ConfigTrigger
{
    public string Hotkey { get; init; } = string.Empty;

    public string Action { get; init; } = string.Empty;
}
