namespace DeviceControl.Core.Models;

/// <summary>
/// Root of a device-control configuration document.
/// Plain data only: loading, validation, and persistence live in
/// <c>DeviceControl.Core.Config</c>.
/// </summary>
public sealed record ConfigDocument
{
    /// <summary>The only configuration schema version understood by this build.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Version of the JSON shape. Required in the file; defaults to <see cref="CurrentSchemaVersion"/>.</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Application settings. Never null; missing sections fall back to defaults.</summary>
    public ConfigSettings Settings { get; init; } = new();

    /// <summary>
    /// Declared actions. Built-in action ids are always known even when they are not
    /// listed here; declaring one only customizes it (for example the device picker).
    /// </summary>
    public IReadOnlyList<ConfigAction> Actions { get; init; } = Array.Empty<ConfigAction>();

    /// <summary>Hotkey bindings, each mapping a combo string to an action id.</summary>
    public IReadOnlyList<ConfigTrigger> Triggers { get; init; } = Array.Empty<ConfigTrigger>();
}
