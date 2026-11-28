namespace DeviceControl.Core.Hotkeys;

/// <summary>
/// Maps one hotkey combo to the action id it triggers.
/// </summary>
public sealed record HotkeyBinding(HotkeyCombo Combo, string ActionId);
