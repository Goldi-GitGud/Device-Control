namespace DeviceControl.Core.Hotkeys;

/// <summary>
/// Outcome of a conflict check: every combo that another application already owns.
/// A clean report means raw input can observe all combos without any of them being reserved.
/// </summary>
public sealed class HotkeyConflictReport
{
    /// <summary>Creates a report over the given conflicts.</summary>
    public HotkeyConflictReport(IReadOnlyList<HotkeyConflict> conflicts)
    {
        ArgumentNullException.ThrowIfNull(conflicts);
        Conflicts = conflicts;
    }

    /// <summary>A report with no conflicts.</summary>
    public static HotkeyConflictReport Clean { get; } = new(Array.Empty<HotkeyConflict>());

    /// <summary>The conflicting combos, in check order.</summary>
    public IReadOnlyList<HotkeyConflict> Conflicts { get; }

    /// <summary>True when no combo is owned by another application.</summary>
    public bool IsClean => Conflicts.Count == 0;
}
