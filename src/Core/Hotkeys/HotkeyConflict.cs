namespace DeviceControl.Core.Hotkeys;

/// <summary>
/// One combo that could not be reserved for a conflict check.
/// <see cref="ErrorCode"/> is the platform error (1409 on Windows means
/// <c>ERROR_HOTKEY_ALREADY_REGISTERED</c>), and <see cref="Message"/> names the exact combo.
/// </summary>
public sealed record HotkeyConflict(HotkeyCombo Combo, int ErrorCode, string Message);
