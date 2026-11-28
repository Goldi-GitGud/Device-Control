namespace DeviceControl.Core.Hotkeys;

/// <summary>
/// Data for <see cref="IHotkeyProvider.Pressed"/>.
/// </summary>
public sealed class HotkeyPressedEventArgs : EventArgs
{
    /// <summary>Creates event data for a pressed combo.</summary>
    public HotkeyPressedEventArgs(HotkeyCombo combo, string? actionId)
    {
        Combo = combo;
        ActionId = actionId;
    }

    /// <summary>The combo that was pressed.</summary>
    public HotkeyCombo Combo { get; }

    /// <summary>The action id bound to the combo at the time it fired, when one was bound.</summary>
    public string? ActionId { get; }
}
