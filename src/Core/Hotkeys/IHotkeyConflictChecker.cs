namespace DeviceControl.Core.Hotkeys;

public interface IHotkeyConflictChecker
{
    HotkeyConflictReport Check(IEnumerable<HotkeyCombo> combos);
}
