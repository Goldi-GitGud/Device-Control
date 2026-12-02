namespace DeviceControl.Core.Models;

public sealed record ConfigSettings
{
    public ConfigLogging Logging { get; init; } = new();

    public bool Autostart { get; init; }

    public ConfigPanic Panic { get; init; } = new();
}
