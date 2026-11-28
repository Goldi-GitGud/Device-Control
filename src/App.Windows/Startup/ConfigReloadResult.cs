using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Startup;

/// <summary>
/// Outcome of a start or reload. <see cref="Errors"/> carries field-level problems when
/// the configuration was refused; the previous configuration stays active in that case.
/// </summary>
/// <remarks>
/// <see cref="Success"/> means the configuration was accepted. It does not by itself mean
/// every subsystem came up: <see cref="HotkeysRunning"/> reports the actual hotkey state,
/// <see cref="Warnings"/> carries non-fatal problems such as combos owned by another
/// application, and <see cref="DegradedHandlerCount"/> counts handler providers that failed
/// while registering. A caller that claims success must surface these fields too.
/// </remarks>
public sealed record ConfigReloadResult(
    bool Success,
    ConfigDocument? Config,
    IReadOnlyList<ConfigError> Errors)
{
    /// <summary>Number of triggers in the active configuration.</summary>
    public int TriggerCount => Config?.Triggers.Count ?? 0;

    /// <summary>Non-fatal problems found while applying the configuration.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    /// <summary>True when the hotkey provider was running after this start/reload.</summary>
    public bool HotkeysRunning { get; init; }

    /// <summary>Why hotkeys are not running, when <see cref="HotkeysRunning"/> is false.</summary>
    public string? HotkeyFailureReason { get; init; }

    /// <summary>Number of handler providers (and explicit registrations) that failed.</summary>
    public int DegradedHandlerCount { get; init; }
}
