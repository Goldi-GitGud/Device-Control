using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Startup;

public sealed record ConfigReloadResult(
    bool Success,
    ConfigDocument? Config,
    IReadOnlyList<ConfigError> Errors)
{
    public int TriggerCount => Config?.Triggers.Count ?? 0;

    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    public bool HotkeysRunning { get; init; }

    public string? HotkeyFailureReason { get; init; }

    public int DegradedHandlerCount { get; init; }
}
