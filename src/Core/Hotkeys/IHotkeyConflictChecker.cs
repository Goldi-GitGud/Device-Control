namespace DeviceControl.Core.Hotkeys;

/// <summary>
/// Checks whether other applications already own a combo. Implementations must not leave a
/// combo reserved: the registration used for the check is released before the call returns,
/// so games and other apps still see the key.
/// </summary>
public interface IHotkeyConflictChecker
{
    /// <summary>
    /// Checks the supplied combos synchronously. Safe to call while loading configuration.
    /// </summary>
    /// <exception cref="ArgumentException">A combo is not a valid hotkey.</exception>
    HotkeyConflictReport Check(IEnumerable<HotkeyCombo> combos);
}
