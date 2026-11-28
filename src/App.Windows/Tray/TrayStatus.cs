namespace DeviceControl.App.Windows.Tray;

/// <summary>
/// The facts the tray uses to describe itself. Kept as plain data so status text can be
/// tested without creating a tray icon.
/// </summary>
public readonly record struct TrayStatusSnapshot(
    bool ConfigValid,
    int TriggerCount,
    bool HotkeysRunning,
    int ConfigErrorCount,
    int HotkeyWarningCount = 0,
    int DegradedHandlerCount = 0,
    string? DeviceStatusSummary = null)
{
    /// <summary>The state before configuration is loaded: nothing is running.</summary>
    public static TrayStatusSnapshot Empty { get; } = new(false, 0, false, 0);
}

/// <summary>
/// Honest status text for the tray menu and tooltip. It names the device actions this build
/// actually has, so a stale binary or a missing handler is not mistaken for a working one.
/// </summary>
public static class TrayStatus
{
    /// <summary>The note every status carries: what works, and the build it belongs to.</summary>
    public const string DeviceActionsNote =
        "Device actions (M3): mic, camera, Bluetooth, WiFi, Ethernet, panic.";

    /// <summary>Maximum length the Windows tray tooltip accepts.</summary>
    public const int TooltipMaxLength = 63;

    /// <summary>Describes the current state in one line.</summary>
    public static string Describe(TrayStatusSnapshot snapshot)
    {
        string state;
        if (!snapshot.ConfigValid)
        {
            if (snapshot.HotkeysRunning && snapshot.TriggerCount > 0)
            {
                state = $"Config reload failed ({snapshot.ConfigErrorCount} error(s)); "
                    + $"previous {snapshot.TriggerCount} hotkey(s) still active.";
            }
            else
            {
                state = snapshot.ConfigErrorCount > 0
                    ? $"Config invalid ({snapshot.ConfigErrorCount} error(s)); hotkeys stopped."
                    : "Config not loaded; hotkeys stopped.";
            }
        }
        else if (!snapshot.HotkeysRunning)
        {
            state = snapshot.TriggerCount == 0
                ? "No hotkeys configured."
                : $"Hotkeys stopped ({snapshot.TriggerCount} configured).";
        }
        else if (snapshot.TriggerCount == 0)
        {
            state = "No hotkeys configured.";
        }
        else
        {
            state = $"Hotkeys active ({snapshot.TriggerCount}).";
        }

        if (snapshot.HotkeyWarningCount > 0)
        {
            state += $" {snapshot.HotkeyWarningCount} hotkey warning(s), see the notification.";
        }

        if (snapshot.DegradedHandlerCount > 0)
        {
            state += $" {snapshot.DegradedHandlerCount} action provider(s) failed, see the log.";
        }

        var text = state + " " + DeviceActionsNote;
        if (!string.IsNullOrWhiteSpace(snapshot.DeviceStatusSummary))
        {
            var summary = snapshot.DeviceStatusSummary.Trim();
            text += " " + (summary.EndsWith('.') ? summary : summary + ".");
        }

        return text;
    }

    /// <summary>Describes the state for the tray tooltip, truncated to the platform limit.</summary>
    public static string Tooltip(TrayStatusSnapshot snapshot)
    {
        if (snapshot.ConfigValid
            && snapshot.HotkeysRunning
            && snapshot.HotkeyWarningCount == 0
            && snapshot.DegradedHandlerCount == 0
            && !string.IsNullOrWhiteSpace(snapshot.DeviceStatusSummary))
        {
            var summary = snapshot.DeviceStatusSummary.Trim();
            var tooltip = snapshot.TriggerCount > 0
                ? $"Hotkeys ({snapshot.TriggerCount}) | {summary}"
                : summary;
            return Truncate(tooltip, TooltipMaxLength);
        }

        return Truncate(Describe(snapshot), TooltipMaxLength);
    }

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";
}
