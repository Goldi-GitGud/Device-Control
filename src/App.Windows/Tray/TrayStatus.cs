namespace DeviceControl.App.Windows.Tray;

public readonly record struct TrayStatusSnapshot(
    bool ConfigValid,
    int TriggerCount,
    bool HotkeysRunning,
    int ConfigErrorCount,
    int HotkeyWarningCount = 0,
    int DegradedHandlerCount = 0,
    string? DeviceStatusSummary = null,
    bool IsPortableMode = false,
    IReadOnlyList<string>? PersistedFamilies = null)
{
    public static TrayStatusSnapshot Empty { get; } = new(false, 0, false, 0);
}

public static class TrayStatus
{
    public const string DeviceActionsNote =
        "Device actions: mic, camera, virtual camera, Bluetooth, WiFi, Ethernet, Lockdown, Privacy Curtain, OBS.";

    public const string PortableActionsNote =
        "Portable mode (no service): mic, Bluetooth, Privacy Curtain, OBS, local profiles. Camera/WiFi/Ethernet require the Windows service.";

    public const int TooltipMaxLength = 63;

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

        var actionsNote = snapshot.IsPortableMode ? PortableActionsNote : DeviceActionsNote;
        var text = state + " " + actionsNote;
        if (!string.IsNullOrWhiteSpace(snapshot.DeviceStatusSummary))
        {
            var summary = snapshot.DeviceStatusSummary.Trim();
            text += " " + (summary.EndsWith('.') ? summary : summary + ".");
        }

        if (snapshot.PersistedFamilies is { Count: > 0 })
        {
            text += $" Persisted OFF: {FormatPersistedFamilies(snapshot.PersistedFamilies)} "
                + "(use End Lockdown / Restore all to re-enable).";
        }

        return text;
    }

    public static string Tooltip(TrayStatusSnapshot snapshot)
    {
        if (snapshot.ConfigValid
            && snapshot.HotkeysRunning
            && snapshot.HotkeyWarningCount == 0
            && snapshot.DegradedHandlerCount == 0)
        {
            var prefix = snapshot.IsPortableMode ? "Portable | " : string.Empty;
            var hasPersisted = snapshot.PersistedFamilies is { Count: > 0 };
            var summary = snapshot.DeviceStatusSummary?.Trim();
            var hasActiveSummary = !string.IsNullOrWhiteSpace(summary)
                && !string.Equals(summary, "Devices: none off", StringComparison.Ordinal)
                && !string.Equals(summary, "Devices: all on", StringComparison.Ordinal);

            if (hasPersisted && hasActiveSummary)
            {
                var combined = $"{prefix}{summary} | Stay off: {FormatShortPersistedFamilies(snapshot.PersistedFamilies!)}";
                return Truncate(combined, TooltipMaxLength);
            }

            if (hasPersisted)
            {
                var persistedText = $"{prefix}Persisted OFF: {FormatPersistedFamilies(snapshot.PersistedFamilies!)}";
                return Truncate(persistedText, TooltipMaxLength);
            }

            if (!string.IsNullOrWhiteSpace(summary))
            {
                var tooltip = snapshot.TriggerCount > 0
                    ? $"{prefix}Hotkeys ({snapshot.TriggerCount}) | {summary}"
                    : $"{prefix}{summary}";
                return Truncate(tooltip, TooltipMaxLength);
            }
        }

        return Truncate(Describe(snapshot), TooltipMaxLength);
    }

    private static string FormatPersistedFamilies(IReadOnlyList<string> families) =>
        string.Join(", ", families.Select(static f => f switch
        {
            "mic" or "microphone" => "Microphone",
            "camera" => "Camera",
            "bluetooth" => "Bluetooth",
            "wifi" => "WiFi",
            "ethernet" => "Ethernet",
            _ => f,
        }));

    private static string FormatShortPersistedFamilies(IReadOnlyList<string> families) =>
        string.Join(", ", families.Select(static f => f switch
        {
            "mic" or "microphone" => "Mic",
            "camera" => "Cam",
            "bluetooth" => "BT",
            "wifi" => "WiFi",
            "ethernet" => "Eth",
            _ => f,
        }));

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..(maxLength - 1)] + "…";
}
