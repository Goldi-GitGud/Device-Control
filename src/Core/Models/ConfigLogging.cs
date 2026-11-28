namespace DeviceControl.Core.Models;

/// <summary>Logging settings block.</summary>
public sealed record ConfigLogging
{
    /// <summary>Minimum level that is written. Defaults to <see cref="ConfigLogLevel.Info"/>.</summary>
    public ConfigLogLevel Level { get; init; } = ConfigLogLevel.Info;
}
