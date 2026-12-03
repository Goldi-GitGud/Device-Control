using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

public sealed partial class ShortcutsPage
{
    private void OnTriggerSelectionChanged(object? sender, EventArgs e)
    {
        if (synchronizingSelection)
        {
            return;
        }

        var index = SelectedTriggerIndex;
        synchronizingSelection = true;
        try
        {
            if (index >= 0 && index < triggers.Count)
            {
                var selected = triggers[index];
                hotkeyCaptureBox.HotkeyText = selected.Hotkey;
                SelectActionInComboBox(selected.Action);
            }
            else
            {
                hotkeyCaptureBox.HotkeyText = string.Empty;
            }

            UiThemeApplier.UpdateSemanticForeColor(previewResultLabel, SystemColors.GrayText);
            previewResultLabel.Text = string.Empty;
        }
        finally
        {
            synchronizingSelection = false;
        }

        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
    }

    private void OnTriggerInputChanged(object? sender, EventArgs e)
    {
        if (synchronizingSelection)
        {
            return;
        }

        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
    }

    private void OnTriggerActionSelectionChanged(object? sender, EventArgs e)
    {
        if (synchronizingSelection)
        {
            return;
        }

        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
    }

    private void OnAddTriggerClicked(object? sender, EventArgs e)
    {
        if (!CanCommitTriggerDraft(excludeTriggerIndex: -1, checkExternalConflictLive: true))
        {
            InvalidateConflictCache();
            UpdateTriggerValidationAndConflicts();
            UpdateButtonStates();
            return;
        }

        var trigger = ReadTriggerFromInputs();
        triggers.Add(trigger);
        InvalidateConflictCache();
        RefreshTriggersListView(selectIndex: triggers.Count - 1);
        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
        SetDirty(true);
    }

    private void OnUpdateTriggerClicked(object? sender, EventArgs e)
    {
        var index = SelectedTriggerIndex;
        if (index < 0 || index >= triggers.Count ||
            !CanCommitTriggerDraft(excludeTriggerIndex: index, checkExternalConflictLive: true))
        {
            InvalidateConflictCache();
            UpdateTriggerValidationAndConflicts();
            UpdateButtonStates();
            return;
        }

        triggers[index] = ReadTriggerFromInputs();
        InvalidateConflictCache();
        RefreshTriggersListView(selectIndex: index);
        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
        SetDirty(true);
    }

    private void OnRemoveTriggerClicked(object? sender, EventArgs e)
    {
        var index = SelectedTriggerIndex;
        if (index < 0 || index >= triggers.Count)
        {
            return;
        }

        triggers.RemoveAt(index);
        var nextIndex = triggers.Count == 0 ? -1 : Math.Min(index, triggers.Count - 1);
        RefreshTriggersListView(selectIndex: nextIndex);
        if (nextIndex < 0)
        {
            hotkeyCaptureBox.HotkeyText = string.Empty;
        }

        UiThemeApplier.UpdateSemanticForeColor(previewResultLabel, SystemColors.GrayText);
        previewResultLabel.Text = string.Empty;
        InvalidateConflictCache();
        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
        SetDirty(true);
    }

    private void OnClearTriggerClicked(object? sender, EventArgs e)
    {
        synchronizingSelection = true;
        try
        {
            SelectListViewRow(triggersListView, -1);
            hotkeyCaptureBox.HotkeyText = string.Empty;
            UiThemeApplier.UpdateSemanticForeColor(previewResultLabel, SystemColors.GrayText);
            previewResultLabel.Text = string.Empty;
        }
        finally
        {
            synchronizingSelection = false;
        }

        InvalidateConflictCache();
        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
    }

    private ConfigTrigger ReadTriggerFromInputs()
    {
        var hotkey = hotkeyCaptureBox.HotkeyText.Trim();
        var action = triggerActionComboBox.SelectedItem as string ?? string.Empty;
        return new ConfigTrigger
        {
            Hotkey = hotkey,
            Action = action,
        };
    }

    private void RefreshTriggersListView(int selectIndex)
    {
        synchronizingSelection = true;
        triggersListView.BeginUpdate();
        try
        {
            triggersListView.Items.Clear();
            var knownIds = BuildKnownActionIdSet();
            var seenCanonicals = new HashSet<string>(StringComparer.Ordinal);
            var actionCounts = CountTriggersByAction();

            foreach (var trigger in triggers)
            {
                var status = DescribeTriggerRowStatus(trigger, knownIds, seenCanonicals, actionCounts);
                var item = new ListViewItem(new[]
                {
                    trigger.Hotkey,
                    FormatActionDisplay(trigger.Action),
                    status,
                });
                triggersListView.Items.Add(item);
            }

            if (selectIndex >= 0 && selectIndex < triggersListView.Items.Count)
            {
                triggersListView.Items[selectIndex].Selected = true;
                var selected = triggers[selectIndex];
                hotkeyCaptureBox.HotkeyText = selected.Hotkey;
                SelectActionInComboBox(selected.Action);
            }
        }
        finally
        {
            triggersListView.EndUpdate();
            synchronizingSelection = false;
        }
    }

    private void RefreshActionSelector(string? preferredSelection)
    {
        var previous = preferredSelection ?? (triggerActionComboBox.SelectedItem as string);
        var items = new List<string>(ConfigActionCatalog.BuiltInActionIds.Count + profileActionIds.Count + customActions.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var builtIn in ConfigActionCatalog.BuiltInActionIds)
        {
            if (seen.Add(builtIn))
            {
                items.Add(builtIn);
            }
        }

        foreach (var profileId in profileActionIds)
        {
            if (!string.IsNullOrWhiteSpace(profileId) && seen.Add(profileId))
            {
                items.Add(profileId);
            }
        }

        foreach (var custom in customActions)
        {
            var id = custom.Action.Id;
            if (!string.IsNullOrWhiteSpace(id) && seen.Add(id))
            {
                items.Add(id);
            }
        }

        synchronizingSelection = true;
        try
        {
            triggerActionComboBox.BeginUpdate();
            triggerActionComboBox.Items.Clear();
            foreach (var id in items)
            {
                triggerActionComboBox.Items.Add(id);
            }

            SelectActionInComboBox(previous);
        }
        finally
        {
            triggerActionComboBox.EndUpdate();
            synchronizingSelection = false;
        }
    }

    private void SelectActionInComboBox(string? actionId)
    {
        if (string.IsNullOrEmpty(actionId))
        {
            triggerActionComboBox.SelectedIndex = -1;
            return;
        }

        for (var i = 0; i < triggerActionComboBox.Items.Count; i++)
        {
            if (string.Equals(triggerActionComboBox.Items[i] as string, actionId, StringComparison.Ordinal))
            {
                triggerActionComboBox.SelectedIndex = i;
                return;
            }
        }

        triggerActionComboBox.SelectedIndex = -1;
    }

    internal static string FormatActionDisplay(string? actionId) =>
        actionId switch
        {
            ConfigActionCatalog.PanicAll => "Lockdown All",
            ConfigActionCatalog.PanicRestore => "End Lockdown / Restore All",
            _ => actionId ?? string.Empty,
        };

    private static void OnTriggerActionFormat(object? sender, ListControlConvertEventArgs e)
    {
        if (e.ListItem is string actionId)
        {
            e.Value = FormatActionDisplay(actionId);
        }
    }

    private void UpdateTriggerValidationAndConflicts()
    {
        var inputMessage = BuildTriggerInputValidationMessage();
        var listErrors = ValidateTriggersOnlySummary();
        var duplicateActionWarning = BuildDuplicateActionWarningMessage();

        if (!string.IsNullOrEmpty(inputMessage))
        {
            UiThemeApplier.UpdateSemanticForeColor(triggerValidationLabel, SystemColors.ControlText);
            var showInlineWarning = string.IsNullOrWhiteSpace(hotkeyCaptureBox.HotkeyText)
                && !hotkeyCaptureBox.IsRecording
                && string.IsNullOrEmpty(hotkeyCaptureBox.LastCaptureError)
                && !string.IsNullOrEmpty(duplicateActionWarning);
            triggerValidationLabel.Text = showInlineWarning
                ? inputMessage + " " + duplicateActionWarning
                : inputMessage;
        }
        else if (!string.IsNullOrEmpty(listErrors))
        {
            UiThemeApplier.UpdateSemanticForeColor(triggerValidationLabel, SystemColors.ControlText);
            triggerValidationLabel.Text = listErrors;
        }
        else if (!string.IsNullOrEmpty(duplicateActionWarning))
        {
            UiThemeApplier.UpdateSemanticForeColor(triggerValidationLabel, SystemColors.InfoText);
            triggerValidationLabel.Text = duplicateActionWarning;
        }
        else
        {
            UiThemeApplier.UpdateSemanticForeColor(triggerValidationLabel, SystemColors.GrayText);
            triggerValidationLabel.Text = "Trigger input is valid.";
        }

        UpdateConflictWarnings();
    }

    private string? BuildDuplicateActionWarningMessage()
    {
        if (triggerActionComboBox.SelectedItem is not string actionId || string.IsNullOrWhiteSpace(actionId))
        {
            return null;
        }

        var otherHotkeys = FindOtherHotkeysForAction(actionId, excludeIndex: SelectedTriggerIndex);
        if (otherHotkeys.Count == 0)
        {
            return null;
        }

        return $"Warning: '{FormatActionDisplay(actionId)}' is already assigned to {string.Join(", ", otherHotkeys)}. Multiple shortcuts for the same action are allowed.";
    }

    private List<string> FindOtherHotkeysForAction(string actionId, int excludeIndex)
    {
        var otherHotkeys = new List<string>();
        for (var i = 0; i < triggers.Count; i++)
        {
            if (i == excludeIndex)
            {
                continue;
            }

            if (string.Equals(triggers[i].Action, actionId, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(triggers[i].Hotkey))
            {
                otherHotkeys.Add(triggers[i].Hotkey.Trim());
            }
        }

        return otherHotkeys;
    }

    private Dictionary<string, int> CountTriggersByAction()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var trigger in triggers)
        {
            if (string.IsNullOrWhiteSpace(trigger.Action))
            {
                continue;
            }

            counts[trigger.Action] = counts.TryGetValue(trigger.Action, out var current) ? current + 1 : 1;
        }

        return counts;
    }

    private string? BuildTriggerInputValidationMessage()
    {
        if (hotkeyCaptureBox.IsRecording)
        {
            if (!string.IsNullOrEmpty(hotkeyCaptureBox.LastCaptureError))
            {
                return hotkeyCaptureBox.LastCaptureError;
            }

            return "Recording shortcut: press key combination (Esc to cancel, Backspace/Delete to clear).";
        }

        if (!string.IsNullOrEmpty(hotkeyCaptureBox.LastCaptureError))
        {
            return hotkeyCaptureBox.LastCaptureError;
        }

        var hotkeyText = hotkeyCaptureBox.HotkeyText;
        if (string.IsNullOrWhiteSpace(hotkeyText))
        {
            return "Enter or record a hotkey (e.g. Ctrl+Alt+M or F13).";
        }

        if (!HotkeyParser.TryParse(hotkeyText, out var combo, out var parseError))
        {
            return parseError;
        }

        var selectedIndex = SelectedTriggerIndex;
        if (TryFindDuplicateTriggerIndex(combo, excludeIndex: selectedIndex, out var duplicateIndex))
        {
            return $"Duplicate hotkey '{combo.Display}' (already bound to '{FormatActionDisplay(triggers[duplicateIndex].Action)}').";
        }

        if (selectedIndex >= 0 && selectedIndex < triggers.Count)
        {
            var selectedAction = triggers[selectedIndex].Action;
            var knownIds = BuildKnownActionIdSet();
            if (!string.IsNullOrWhiteSpace(selectedAction) && !knownIds.Contains(selectedAction))
            {
                return $"Unknown action id '{selectedAction}'. Select a valid action and click Update.";
            }
        }

        if (!HasValidSelectedTriggerAction())
        {
            return "Select a valid action for this trigger.";
        }

        return null;
    }

    private string? ValidateTriggersOnlySummary()
    {
        var errors = ShortcutsValidation.ValidateAll(customActions, preservedNonCustomActions, triggers, profileActionIds);
        foreach (var error in errors)
        {
            if (error.Path.StartsWith("$.triggers", StringComparison.Ordinal))
            {
                return error.ToString();
            }
        }

        return null;
    }

    private bool TryGetValidDraftCombo(out HotkeyCombo combo)
    {
        if (hotkeyCaptureBox.IsRecording ||
            !string.IsNullOrEmpty(hotkeyCaptureBox.LastCaptureError) ||
            string.IsNullOrWhiteSpace(hotkeyCaptureBox.HotkeyText))
        {
            combo = default;
            return false;
        }

        return HotkeyParser.TryParse(hotkeyCaptureBox.HotkeyText, out combo, out _);
    }

    private bool TryFindDuplicateTriggerIndex(HotkeyCombo combo, int excludeIndex, out int duplicateIndex)
    {
        var canonical = combo.Canonical;
        for (var i = 0; i < triggers.Count; i++)
        {
            if (i == excludeIndex)
            {
                continue;
            }

            if (HotkeyParser.TryParse(triggers[i].Hotkey, out var existingCombo, out _) &&
                string.Equals(existingCombo.Canonical, canonical, StringComparison.Ordinal))
            {
                duplicateIndex = i;
                return true;
            }
        }

        duplicateIndex = -1;
        return false;
    }

    private bool HasValidSelectedTriggerAction() =>
        triggerActionComboBox.SelectedItem is string actionId &&
        !string.IsNullOrWhiteSpace(actionId) &&
        BuildKnownActionIdSet().Contains(actionId);

    private bool CanCommitTriggerDraft(int excludeTriggerIndex, bool checkExternalConflictLive)
    {
        if (!TryGetValidDraftCombo(out var combo))
        {
            return false;
        }

        if (TryFindDuplicateTriggerIndex(combo, excludeTriggerIndex, out _))
        {
            return false;
        }

        if (!HasValidSelectedTriggerAction())
        {
            return false;
        }

        if (!checkExternalConflictLive)
        {
            return !hasDraftExternalConflict;
        }

        try
        {
            var report = services.ConflictChecker.Check(new[] { combo });
            return !report.Conflicts.Any(c => string.Equals(c.Combo.Canonical, combo.Canonical, StringComparison.Ordinal));
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static string DescribeTriggerRowStatus(
        ConfigTrigger trigger,
        HashSet<string> knownIds,
        HashSet<string> seenCanonicals,
        IReadOnlyDictionary<string, int> actionCounts)
    {
        if (!HotkeyParser.TryParse(trigger.Hotkey, out var combo, out var hotkeyError))
        {
            return hotkeyError;
        }

        if (!seenCanonicals.Add(combo.Canonical))
        {
            return "Duplicate hotkey";
        }

        if (string.IsNullOrWhiteSpace(trigger.Action) || !knownIds.Contains(trigger.Action))
        {
            return "Unknown action";
        }

        if (actionCounts.TryGetValue(trigger.Action, out var count) && count > 1)
        {
            return "Valid \u2014 duplicate action";
        }

        return "Valid";
    }
}
