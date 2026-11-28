namespace DeviceControl.Core.Hotkeys;

/// <summary>
/// Modifier keys that may appear in a hotkey combo.
/// </summary>
[Flags]
public enum HotkeyModifiers
{
    /// <summary>No modifier.</summary>
    None = 0,

    /// <summary>Ctrl.</summary>
    Control = 1 << 0,

    /// <summary>Alt.</summary>
    Alt = 1 << 1,

    /// <summary>Shift.</summary>
    Shift = 1 << 2,

    /// <summary>The Windows key.</summary>
    Win = 1 << 3,
}
