namespace DeviceControl.Core.Models;

/// <summary>Application settings block of the configuration.</summary>
public sealed record ConfigSettings
{
    /// <summary>Logging settings.</summary>
    public ConfigLogging Logging { get; init; } = new();

    /// <summary>Whether the application should start at user logon.</summary>
    public bool Autostart { get; init; }

    /// <summary>Membership of the panic-all action.</summary>
    public ConfigPanic Panic { get; init; } = new();
}
