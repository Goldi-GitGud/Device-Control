namespace DeviceControl.Core.Hotkeys;

public sealed record HotkeyConflict(HotkeyCombo Combo, int ErrorCode, string Message);
