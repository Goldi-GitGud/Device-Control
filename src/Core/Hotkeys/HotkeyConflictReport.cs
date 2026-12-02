namespace DeviceControl.Core.Hotkeys;

public sealed class HotkeyConflictReport
{
    public HotkeyConflictReport(IReadOnlyList<HotkeyConflict> conflicts)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        Conflicts = conflicts;
    }

    public static HotkeyConflictReport Clean { get; } = new(Array.Empty<HotkeyConflict>());

    public IReadOnlyList<HotkeyConflict> Conflicts { get; }

    public bool IsClean => Conflicts.Count == 0;
}
