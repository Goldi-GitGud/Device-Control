using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

public sealed partial class ShortcutsPage
{
    private void UpdateConflictWarnings()
    {
        var hasValidDraftCombo = TryGetValidDraftCombo(out var draftCombo);
        var snapshot = CheckExternalConflicts(hasValidDraftCombo ? draftCombo : null);

        if (snapshot.CheckerError is not null)
        {
            hasDraftExternalConflict = false;
            UiThemeApplier.UpdateSemanticForeColor(conflictWarningLabel, SystemColors.GrayText);
            conflictWarningLabel.Text = $"Conflict check unavailable: {snapshot.CheckerError}";
            return;
        }

        hasDraftExternalConflict =
            hasValidDraftCombo &&
            snapshot.ConflictsByCanonical.ContainsKey(draftCombo.Canonical);

        if (snapshot.CheckedCount == 0)
        {
            UiThemeApplier.UpdateSemanticForeColor(conflictWarningLabel, SystemColors.GrayText);
            conflictWarningLabel.Text = string.Empty;
            return;
        }

        if (snapshot.AllConflicts.Count == 0)
        {
            UiThemeApplier.UpdateSemanticForeColor(conflictWarningLabel, SystemColors.GrayText);
            conflictWarningLabel.Text = "No external hotkey conflicts detected.";
            return;
        }

        UiThemeApplier.UpdateSemanticForeColor(conflictWarningLabel, UiThemeApplier.ErrorSemanticColor);
        conflictWarningLabel.Text =
            "Blocked \u2014 hotkey already in use by Windows or another app: " +
            string.Join("; ", snapshot.AllConflicts.Select(conflict => conflict.Message));
    }

    private ConflictCheckSnapshot CheckExternalConflicts(HotkeyCombo? draftCombo)
    {
        var combos = new List<HotkeyCombo>();
        var seenCanonicals = new HashSet<string>(StringComparer.Ordinal);
        CollectTriggerCombos(combos, seenCanonicals);

        if (draftCombo is { } draft && seenCanonicals.Add(draft.Canonical))
        {
            combos.Add(draft);
        }

        if (combos.Count == 0)
        {
            InvalidateConflictCache();
            return ConflictCheckSnapshot.Empty;
        }

        var queryKey = string.Join(
            "|",
            combos.OrderBy(c => c.Canonical, StringComparer.Ordinal).Select(c => c.Canonical));

        if (string.Equals(queryKey, lastConflictQueryKey, StringComparison.Ordinal) &&
            lastConflictSnapshot is not null)
        {
            return lastConflictSnapshot;
        }

        try
        {
            var report = services.ConflictChecker.Check(combos);
            var byCanonical = new Dictionary<string, HotkeyConflict>(StringComparer.Ordinal);
            foreach (var conflict in report.Conflicts)
            {
                byCanonical.TryAdd(conflict.Combo.Canonical, conflict);
            }

            var snapshot = new ConflictCheckSnapshot(combos.Count, report.Conflicts, byCanonical, CheckerError: null);
            lastConflictQueryKey = queryKey;
            lastConflictSnapshot = snapshot;
            return snapshot;
        }
        catch (Exception ex)
        {
            InvalidateConflictCache();
            return new ConflictCheckSnapshot(
                combos.Count,
                Array.Empty<HotkeyConflict>(),
                new Dictionary<string, HotkeyConflict>(StringComparer.Ordinal),
                ex.Message);
        }
    }

    private void InvalidateConflictCache()
    {
        lastConflictQueryKey = null;
        lastConflictSnapshot = null;
    }

    private IReadOnlyList<ConfigError> CheckTriggerListConflicts()
    {
        var combos = new List<HotkeyCombo>();
        var seenCanonicals = new HashSet<string>(StringComparer.Ordinal);
        var parsedTriggers = CollectTriggerCombos(combos, seenCanonicals);

        if (combos.Count == 0)
        {
            return Array.Empty<ConfigError>();
        }

        HotkeyConflictReport report;
        try
        {
            report = services.ConflictChecker.Check(combos);
        }
        catch (Exception)
        {
            // Keep ValidatePage non-crashing when the external conflict checker itself fails.
            return Array.Empty<ConfigError>();
        }

        if (report.IsClean)
        {
            return Array.Empty<ConfigError>();
        }

        var byCanonical = new Dictionary<string, HotkeyConflict>(StringComparer.Ordinal);
        foreach (var conflict in report.Conflicts)
        {
            byCanonical.TryAdd(conflict.Combo.Canonical, conflict);
        }

        var errors = new List<ConfigError>();
        for (var i = 0; i < parsedTriggers.Length; i++)
        {
            if (parsedTriggers[i].Parsed &&
                byCanonical.TryGetValue(parsedTriggers[i].Combo.Canonical, out var conflict))
            {
                errors.Add(new ConfigError($"$.triggers[{i}].hotkey", conflict.Message));
            }
        }

        return errors;
    }

    private (bool Parsed, HotkeyCombo Combo)[] CollectTriggerCombos(
        List<HotkeyCombo> combos,
        HashSet<string> seenCanonicals)
    {
        var parsedTriggers = new (bool Parsed, HotkeyCombo Combo)[triggers.Count];
        for (var i = 0; i < triggers.Count; i++)
        {
            if (HotkeyParser.TryParse(triggers[i].Hotkey, out var combo, out _))
            {
                parsedTriggers[i] = (true, combo);
                if (seenCanonicals.Add(combo.Canonical))
                {
                    combos.Add(combo);
                }
            }
        }

        return parsedTriggers;
    }

    private sealed record ConflictCheckSnapshot(
        int CheckedCount,
        IReadOnlyList<HotkeyConflict> AllConflicts,
        IReadOnlyDictionary<string, HotkeyConflict> ConflictsByCanonical,
        string? CheckerError)
    {
        public static ConflictCheckSnapshot Empty { get; } = new(
            0,
            Array.Empty<HotkeyConflict>(),
            new Dictionary<string, HotkeyConflict>(StringComparer.Ordinal),
            CheckerError: null);
    }
}
