namespace DeviceControl.Core.Models;

public sealed record ConfigLogging
{
    public ConfigLogLevel Level { get; init; } = ConfigLogLevel.Info;
}
