namespace DeviceControl.Core.Hotkeys;

public sealed class HotkeyPressedEventArgs : EventArgs
{
    public HotkeyPressedEventArgs(HotkeyCombo combo, string? actionId)
    {
        Combo = combo;
        ActionId = actionId;
    }

    public HotkeyCombo Combo { get; }

    public string? ActionId { get; }
}
