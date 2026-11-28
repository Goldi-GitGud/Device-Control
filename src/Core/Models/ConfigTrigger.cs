namespace DeviceControl.Core.Models;

/// <summary>
/// A hotkey binding. <see cref="Hotkey"/> is a combo string such as
/// <c>Ctrl+Alt+M</c>; parsing and registration belong to the hotkey provider.
/// </summary>
public sealed record ConfigTrigger
{
    /// <summary>Key combo that fires the action.</summary>
    public string Hotkey { get; init; } = string.Empty;

    /// <summary>Id of the action to run. Must be a built-in id or a declared action id.</summary>
    public string Action { get; init; } = string.Empty;
}
