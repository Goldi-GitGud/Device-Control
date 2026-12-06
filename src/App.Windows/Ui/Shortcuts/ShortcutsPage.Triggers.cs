using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

public sealed partial class ShortcutsPage
{
    private const string DefaultSelectedActionId = "mic.toggle";

    internal static readonly IReadOnlyList<string> BuiltInActionTargets = Array.AsReadOnly(
        new[]
        {
            "mic",
            "camera",
            "vcam",
            "bluetooth",
            "wifi",
            "ethernet",
            "screen",
            "obs.privacy",
            ConfigActionCatalog.PanicAll,
            ConfigActionCatalog.PanicRestore,
        });

    private static readonly IReadOnlyList<string> ToggleableActionTargets = Array.AsReadOnly(
        new[]
        {
            "mic",
            "camera",
            "vcam",
            "bluetooth",
            "wifi",
            "ethernet",
            "screen",
            "obs.privacy",
        });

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

        SyncTriggerActionModeUi();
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
        var action = GetSelectedTriggerActionId();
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
        var currentSelected = GetSelectedTriggerActionId();
        var previous = preferredSelection ?? (string.IsNullOrEmpty(currentSelected) ? null : currentSelected);
        var items = new List<string>(BuiltInActionTargets.Count + profileActionIds.Count + customActions.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var builtIn in BuiltInActionTargets)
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

        var wasSynchronizing = synchronizingSelection;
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
            synchronizingSelection = wasSynchronizing;
        }
    }

    private void SelectActionInComboBox(string? actionId)
    {
        var wasSynchronizing = synchronizingSelection;
        synchronizingSelection = true;
        try
        {
            if (string.IsNullOrEmpty(actionId))
            {
                triggerActionComboBox.SelectedIndex = -1;
                SyncTriggerActionModeUi();
                return;
            }

            var lookupKey = TryDecomposeActionId(actionId, out var targetKey, out var mode)
                ? targetKey
                : actionId;

            var matched = -1;
            for (var i = 0; i < triggerActionComboBox.Items.Count; i++)
            {
                if (string.Equals(triggerActionComboBox.Items[i] as string, lookupKey, StringComparison.Ordinal))
                {
                    matched = i;
                    break;
                }
            }

            triggerActionComboBox.SelectedIndex = matched;
            if (matched >= 0 && mode is { } verb)
            {
                triggerActionModeComboBox.SelectedItem = verb;
            }

            SyncTriggerActionModeUi();
        }
        finally
        {
            synchronizingSelection = wasSynchronizing;
        }
    }

    private string GetSelectedTriggerActionId()
    {
        if (triggerActionComboBox.SelectedItem is not string targetKey || string.IsNullOrWhiteSpace(targetKey))
        {
            return string.Empty;
        }

        if (!SupportsActionMode(targetKey))
        {
            return targetKey;
        }

        return triggerActionModeComboBox.SelectedItem is ConfigActionVerb mode
            ? ComposeActionId(targetKey, mode)
            : string.Empty;
    }

    private void SyncTriggerActionModeUi()
    {
        var supportsMode = SupportsActionMode(triggerActionComboBox.SelectedItem as string);
        var wasSynchronizing = synchronizingSelection;
        synchronizingSelection = true;
        try
        {
            if (supportsMode && triggerActionModeComboBox.SelectedIndex < 0)
            {
                triggerActionModeComboBox.SelectedItem = ConfigActionVerb.Toggle;
            }

            triggerActionModeLabel.Enabled = supportsMode;
            triggerActionModeComboBox.Enabled = supportsMode;
        }
        finally
        {
            synchronizingSelection = wasSynchronizing;
        }

        SyncTriggerActionDeviceUi();
    }

    private void SyncTriggerActionDeviceUi()
    {
        if (triggerDeviceComboBox is null)
        {
            return;
        }

        var actionId = GetSelectedTriggerActionId();
        var isDeviceAction = ConfigActionCatalog.TryParseDeviceAction(actionId, out var family, out _);
        var isVirtualCam = ConfigActionCatalog.IsVirtualCameraAction(actionId);
        var supportsTarget = isDeviceAction || isVirtualCam;

        var wasSynchronizing = synchronizingSelection;
        synchronizingSelection = true;
        try
        {
            triggerDeviceComboBox.BeginUpdate();
            triggerDeviceComboBox.Items.Clear();

            if (!supportsTarget)
            {
                triggerDeviceComboBox.Items.Add(new ActionDeviceChoice(null, "N/A (not a device action)"));
                triggerDeviceComboBox.SelectedIndex = 0;
                triggerDeviceLabel.Enabled = false;
                triggerDeviceComboBox.Enabled = false;
                return;
            }

            triggerDeviceLabel.Enabled = true;
            triggerDeviceComboBox.Enabled = true;

            var savedSelector = FindSavedActionDeviceSelector(actionId);
            triggerDeviceComboBox.Items.Add(ActionDeviceChoice.FamilyDefault);

            var matchedIndex = 0;
            if (isVirtualCam)
            {
                var obsChoice = new ActionDeviceChoice("obs-virtualcam", "OBS Virtual Camera (obs-virtualcam)");
                var obsIdx = triggerDeviceComboBox.Items.Add(obsChoice);
                if (string.Equals(savedSelector, "obs-virtualcam", StringComparison.OrdinalIgnoreCase))
                {
                    matchedIndex = obsIdx;
                }
            }

            if (isDeviceAction)
            {
                var devices = latestHardwareSnapshot.GetFamily(family).Devices;
                foreach (var device in devices)
                {
                    var choice = new ActionDeviceChoice(device.Id, $"{device.Name} ({device.StateLabel}) [{device.Id}]");
                    var idx = triggerDeviceComboBox.Items.Add(choice);
                    if (savedSelector is not null
                        && (string.Equals(device.Id, savedSelector, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(device.Name, savedSelector, StringComparison.OrdinalIgnoreCase)))
                    {
                        matchedIndex = idx;
                    }
                }
            }

            if (savedSelector is not null && matchedIndex == 0)
            {
                matchedIndex = triggerDeviceComboBox.Items.Add(
                    new ActionDeviceChoice(savedSelector, $"{savedSelector} (saved)"));
            }

            triggerDeviceComboBox.SelectedIndex = matchedIndex;
        }
        finally
        {
            triggerDeviceComboBox.EndUpdate();
            synchronizingSelection = wasSynchronizing;
        }
    }

    private string? FindSavedActionDeviceSelector(string actionId)
    {
        if (string.IsNullOrWhiteSpace(actionId))
        {
            return null;
        }

        foreach (var action in preservedNonCustomActions)
        {
            if (string.Equals(action.Id, actionId, StringComparison.Ordinal)
                && !ConfigActionCatalog.IsAutoDeviceTarget(action.Device))
            {
                return action.Device!.Trim();
            }
        }

        return null;
    }

    private void OnTriggerActionDeviceChanged(object? sender, EventArgs e)
    {
        if (synchronizingSelection)
        {
            return;
        }

        var actionId = GetSelectedTriggerActionId();
        if (!ConfigActionCatalog.IsDeviceAction(actionId) && !ConfigActionCatalog.IsVirtualCameraAction(actionId))
        {
            return;
        }

        var chosen = (triggerDeviceComboBox.SelectedItem as ActionDeviceChoice)?.Selector;
        var nextDevice = string.IsNullOrWhiteSpace(chosen) ? ConfigActionCatalog.AutoDevice : chosen;

        var existingIndex = preservedNonCustomActions.FindIndex(a =>
            string.Equals(a.Id, actionId, StringComparison.Ordinal));
        if (existingIndex >= 0)
        {
            if (string.Equals(preservedNonCustomActions[existingIndex].Device, nextDevice, StringComparison.Ordinal))
            {
                return;
            }

            preservedNonCustomActions[existingIndex] = preservedNonCustomActions[existingIndex] with
            {
                Device = nextDevice,
            };
        }
        else if (!ConfigActionCatalog.IsAutoDeviceTarget(nextDevice))
        {
            preservedNonCustomActions.Add(new ConfigAction
            {
                Id = actionId,
                Type = ConfigActionType.Device,
                Device = nextDevice,
            });
        }
        else
        {
            return;
        }

        SetDirty(true);
    }

    private async Task RefreshHardwareTargetsAsync()
    {
        CancelHardwareProbe();
        if (IsDisposed || Disposing)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        hardwareProbeCts = cts;
        try
        {
            var snapshot = await services.ProbeHardwareAsync(cts.Token);
            if (cts.IsCancellationRequested || IsDisposed || Disposing)
            {
                return;
            }

            latestHardwareSnapshot = snapshot;
            if (IsHandleCreated && InvokeRequired)
            {
                BeginInvoke((MethodInvoker)SyncTriggerActionDeviceUi);
            }
            else
            {
                SyncTriggerActionDeviceUi();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
        }
        finally
        {
            if (ReferenceEquals(hardwareProbeCts, cts))
            {
                hardwareProbeCts = null;
            }

            cts.Dispose();
        }
    }

    private void CancelHardwareProbe()
    {
        var existing = Interlocked.Exchange(ref hardwareProbeCts, null);
        if (existing is null)
        {
            return;
        }

        try
        {
            existing.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private sealed class ActionDeviceChoice
    {
        public static ActionDeviceChoice FamilyDefault { get; } = new(null, "Use family default (auto)");

        public ActionDeviceChoice(string? selector, string label)
        {
            Selector = selector;
            Label = label;
        }

        public string? Selector { get; }

        public string Label { get; }

        public override string ToString() => Label;
    }

    internal static bool SupportsActionMode(string? targetKey)
    {
        if (string.IsNullOrEmpty(targetKey))
        {
            return false;
        }

        for (var i = 0; i < ToggleableActionTargets.Count; i++)
        {
            if (string.Equals(ToggleableActionTargets[i], targetKey, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryDecomposeActionId(
        string? actionId,
        out string targetKey,
        out ConfigActionVerb? mode)
    {
        if (!string.IsNullOrEmpty(actionId))
        {
            for (var i = 0; i < ToggleableActionTargets.Count; i++)
            {
                var prefix = ToggleableActionTargets[i];
                if (!actionId.StartsWith(prefix, StringComparison.Ordinal) || actionId.Length <= prefix.Length + 1)
                {
                    continue;
                }

                if (actionId[prefix.Length] != '.')
                {
                    continue;
                }

                var suffix = actionId.AsSpan(prefix.Length + 1);
                if (suffix.Equals("toggle", StringComparison.Ordinal))
                {
                    targetKey = prefix;
                    mode = ConfigActionVerb.Toggle;
                    return true;
                }

                if (suffix.Equals("off", StringComparison.Ordinal))
                {
                    targetKey = prefix;
                    mode = ConfigActionVerb.Off;
                    return true;
                }

                if (suffix.Equals("on", StringComparison.Ordinal))
                {
                    targetKey = prefix;
                    mode = ConfigActionVerb.On;
                    return true;
                }
            }
        }

        targetKey = actionId ?? string.Empty;
        mode = null;
        return false;
    }

    internal static string ComposeActionId(string targetKey, ConfigActionVerb? mode)
    {
        if (!SupportsActionMode(targetKey))
        {
            return targetKey;
        }

        var suffix = mode switch
        {
            ConfigActionVerb.Off => "off",
            ConfigActionVerb.On => "on",
            _ => "toggle",
        };
        return targetKey + "." + suffix;
    }

    internal static string FormatActionTargetDisplay(string? targetKey) =>
        targetKey switch
        {
            "mic" => "Microphone",
            "camera" => "Camera",
            "vcam" => "Virtual Camera",
            "bluetooth" => "Bluetooth",
            "wifi" => "WiFi",
            "ethernet" => "Ethernet",
            "screen" => "Privacy Curtain",
            "obs.privacy" => "OBS Privacy Scene",
            ConfigActionCatalog.PanicAll => "Lockdown All",
            ConfigActionCatalog.PanicRestore => "End Lockdown / Restore All",
            _ => targetKey ?? string.Empty,
        };

    internal static string FormatActionModeDisplay(ConfigActionVerb mode) =>
        mode switch
        {
            ConfigActionVerb.Toggle => "Toggle",
            ConfigActionVerb.Off => "Off",
            ConfigActionVerb.On => "On",
            _ => mode.ToString(),
        };

    internal static string FormatActionDisplay(string? actionId)
    {
        if (TryDecomposeActionId(actionId, out var targetKey, out var mode) && mode is { } verb)
        {
            return $"{FormatActionTargetDisplay(targetKey)} \u2014 {FormatActionModeDisplay(verb)}";
        }

        return FormatActionTargetDisplay(actionId);
    }

    private static void OnTriggerActionFormat(object? sender, ListControlConvertEventArgs e)
    {
        if (e.ListItem is string targetKey)
        {
            e.Value = FormatActionTargetDisplay(targetKey);
        }
    }

    private void UpdateTriggerValidationAndConflicts()
    {
        var inputMessage = BuildTriggerInputValidationMessage();
        var listErrors = ValidateTriggersOnlySummary();
        var duplicateActionWarning = BuildDuplicateActionWarningMessage();

        if (!string.IsNullOrEmpty(inputMessage))
        {
            var showInlineWarning = string.IsNullOrWhiteSpace(hotkeyCaptureBox.HotkeyText)
                && !hotkeyCaptureBox.IsRecording
                && string.IsNullOrEmpty(hotkeyCaptureBox.LastCaptureError)
                && !string.IsNullOrEmpty(duplicateActionWarning);
            UiThemeApplier.UpdateSemanticForeColor(triggerValidationLabel, ResolveTriggerInputForeColor(showInlineWarning));
            triggerValidationLabel.Text = showInlineWarning
                ? inputMessage + " " + duplicateActionWarning
                : inputMessage;
        }
        else if (!string.IsNullOrEmpty(listErrors))
        {
            UiThemeApplier.UpdateSemanticForeColor(triggerValidationLabel, UiThemeApplier.ErrorSemanticColor);
            triggerValidationLabel.Text = listErrors;
        }
        else if (!string.IsNullOrEmpty(duplicateActionWarning))
        {
            UiThemeApplier.UpdateSemanticForeColor(triggerValidationLabel, UiThemeApplier.WarningSemanticColor);
            triggerValidationLabel.Text = duplicateActionWarning;
        }
        else
        {
            UiThemeApplier.UpdateSemanticForeColor(triggerValidationLabel, SystemColors.GrayText);
            triggerValidationLabel.Text = "Trigger input is valid.";
        }

        UpdateConflictWarnings();
    }

    private Color ResolveTriggerInputForeColor(bool showInlineWarning)
    {
        if (!string.IsNullOrEmpty(hotkeyCaptureBox.LastCaptureError) || hotkeyCaptureBox.IsRecording)
        {
            return UiThemeApplier.WarningSemanticColor;
        }

        if (string.IsNullOrWhiteSpace(hotkeyCaptureBox.HotkeyText))
        {
            return showInlineWarning
                ? UiThemeApplier.WarningSemanticColor
                : SystemColors.GrayText;
        }

        return UiThemeApplier.ErrorSemanticColor;
    }

    private string? BuildDuplicateActionWarningMessage()
    {
        var actionId = GetSelectedTriggerActionId();
        if (string.IsNullOrWhiteSpace(actionId))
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

    private bool HasValidSelectedTriggerAction()
    {
        var actionId = GetSelectedTriggerActionId();
        return !string.IsNullOrWhiteSpace(actionId) && BuildKnownActionIdSet().Contains(actionId);
    }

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
