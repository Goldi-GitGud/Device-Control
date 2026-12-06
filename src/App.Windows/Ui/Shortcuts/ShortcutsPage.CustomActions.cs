using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

public sealed partial class ShortcutsPage
{
    private void OnCustomActionSelectionChanged(object? sender, EventArgs e)
    {
        if (synchronizingSelection)
        {
            return;
        }

        var index = SelectedCustomActionIndex;
        if (index >= 0 && index < customActions.Count)
        {
            var action = customActions[index].Action;
            synchronizingSelection = true;
            try
            {
                actionIdTextBox.Text = action.Id;
                actionTypeComboBox.SelectedItem = action.Type;
                SyncCustomActionTypeUi();
                actionPathTextBox.Text = action.Type == ConfigActionType.Launch
                    ? action.Executable ?? string.Empty
                    : action.File ?? string.Empty;
                actionArgumentsTextBox.Text = action.Type == ConfigActionType.Launch
                    ? LaunchArgumentsCodec.Format(action.Arguments)
                    : string.Empty;
            }
            finally
            {
                synchronizingSelection = false;
            }
        }

        UpdateCustomActionValidation();
        UpdateButtonStates();
    }

    private void OnCustomActionTypeChanged(object? sender, EventArgs e)
    {
        SyncCustomActionTypeUi();
        if (!synchronizingSelection)
        {
            UpdateCustomActionValidation();
        }
    }

    private void OnCustomActionInputChanged(object? sender, EventArgs e)
    {
        if (synchronizingSelection)
        {
            return;
        }

        UpdateCustomActionValidation();
    }

    private void OnBrowseFileClicked(object? sender, EventArgs e)
    {
        var selected = browseFile(actionPathTextBox.Text);
        if (!string.IsNullOrWhiteSpace(selected))
        {
            actionPathTextBox.Text = selected;
        }
    }

    private void OnAddCustomActionClicked(object? sender, EventArgs e)
    {
        var draft = ReadCustomActionFromInputs();
        customActions.Add(draft);

        RefreshCustomActionsListView(selectIndex: customActions.Count - 1);
        RefreshActionSelector(preferredSelection: triggerActionComboBox.SelectedItem as string ?? draft.Action.Id);
        RefreshTriggersListView(selectIndex: SelectedTriggerIndex);
        UpdateCustomActionValidation();
        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
        SetDirty(true);
    }

    private void OnUpdateCustomActionClicked(object? sender, EventArgs e)
    {
        var index = SelectedCustomActionIndex;
        if (index < 0 || index >= customActions.Count)
        {
            return;
        }

        var draft = ReadCustomActionFromInputs();
        customActions[index] = draft;

        RefreshCustomActionsListView(selectIndex: index);
        RefreshActionSelector(preferredSelection: triggerActionComboBox.SelectedItem as string);
        RefreshTriggersListView(selectIndex: SelectedTriggerIndex);
        UpdateCustomActionValidation();
        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
        SetDirty(true);
    }

    private void OnRemoveCustomActionClicked(object? sender, EventArgs e)
    {
        var index = SelectedCustomActionIndex;
        if (index < 0 || index >= customActions.Count)
        {
            return;
        }

        customActions.RemoveAt(index);
        var nextIndex = customActions.Count == 0 ? -1 : Math.Min(index, customActions.Count - 1);
        RefreshCustomActionsListView(selectIndex: nextIndex);
        if (nextIndex < 0)
        {
            ClearCustomActionInputs();
        }

        RefreshActionSelector(preferredSelection: triggerActionComboBox.SelectedItem as string);
        RefreshTriggersListView(selectIndex: SelectedTriggerIndex);
        UpdateCustomActionValidation();
        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
        SetDirty(true);
    }

    private ShortcutsValidation.CustomActionDraft ReadCustomActionFromInputs()
    {
        var id = actionIdTextBox.Text.Trim();
        var type = SelectedCustomActionType;
        var path = actionPathTextBox.Text.Trim();

        if (type == ConfigActionType.Launch)
        {
            var argsOk = LaunchArgumentsCodec.TryParse(
                actionArgumentsTextBox.Text,
                out var arguments,
                out var argsError);

            return new ShortcutsValidation.CustomActionDraft(
                new ConfigAction
                {
                    Id = id,
                    Type = ConfigActionType.Launch,
                    Executable = path,
                    Arguments = arguments,
                },
                argsOk ? null : argsError);
        }

        return new ShortcutsValidation.CustomActionDraft(
            new ConfigAction
            {
                Id = id,
                Type = ConfigActionType.Audio,
                File = path,
            },
            ArgumentsParseError: null);
    }

    private ConfigActionType SelectedCustomActionType =>
        actionTypeComboBox.SelectedItem is ConfigActionType type ? type : ConfigActionType.Launch;

    private void SyncCustomActionTypeUi()
    {
        var isLaunch = SelectedCustomActionType == ConfigActionType.Launch;
        actionPathLabel.Text = isLaunch ? "Executable:" : "Audio file:";
        actionPathTextBox.PlaceholderText = isLaunch
            ? @"C:\Windows\System32\notepad.exe"
            : @"C:\Windows\Media\Windows Notify System Generic.wav";
        actionArgumentsTextBox.Enabled = isLaunch;
        if (!isLaunch)
        {
            actionArgumentsTextBox.Text = string.Empty;
        }
    }

    private void ClearCustomActionInputs()
    {
        synchronizingSelection = true;
        try
        {
            actionIdTextBox.Text = string.Empty;
            actionTypeComboBox.SelectedItem = ConfigActionType.Launch;
            SyncCustomActionTypeUi();
            actionPathTextBox.Text = string.Empty;
            actionArgumentsTextBox.Text = string.Empty;
        }
        finally
        {
            synchronizingSelection = false;
        }
    }

    private void RefreshCustomActionsListView(int selectIndex)
    {
        synchronizingSelection = true;
        customActionsListView.BeginUpdate();
        try
        {
            customActionsListView.Items.Clear();
            foreach (var draft in customActions)
            {
                var action = draft.Action;
                var target = action.Type == ConfigActionType.Launch
                    ? FormatLaunchTarget(action)
                    : action.File ?? string.Empty;

                var item = new ListViewItem(new[]
                {
                    action.Id,
                    action.Type.ToString().ToLowerInvariant(),
                    target,
                });
                customActionsListView.Items.Add(item);
            }

            if (selectIndex >= 0 && selectIndex < customActionsListView.Items.Count)
            {
                customActionsListView.Items[selectIndex].Selected = true;
                var selected = customActions[selectIndex].Action;
                actionIdTextBox.Text = selected.Id;
                actionTypeComboBox.SelectedItem = selected.Type;
                SyncCustomActionTypeUi();
                actionPathTextBox.Text = selected.Type == ConfigActionType.Launch
                    ? selected.Executable ?? string.Empty
                    : selected.File ?? string.Empty;
                actionArgumentsTextBox.Text = selected.Type == ConfigActionType.Launch
                    ? LaunchArgumentsCodec.Format(selected.Arguments)
                    : string.Empty;
            }
        }
        finally
        {
            customActionsListView.EndUpdate();
            synchronizingSelection = false;
        }
    }

    private void UpdateCustomActionValidation()
    {
        var allErrors = ShortcutsValidation.ValidateAll(customActions, preservedNonCustomActions, triggers);
        var listActionError = allErrors.FirstOrDefault(e => e.Path.StartsWith("$.actions", StringComparison.Ordinal));

        var hasAnyInput = !string.IsNullOrWhiteSpace(actionIdTextBox.Text) ||
                          !string.IsNullOrWhiteSpace(actionPathTextBox.Text) ||
                          !string.IsNullOrWhiteSpace(actionArgumentsTextBox.Text);

        if (hasAnyInput)
        {
            var reservedIds = BuildReservedNonCustomIdSet();
            var draft = ReadCustomActionFromInputs();
            var draftErrors = ShortcutsValidation.ValidateCustomAction(draft, "$.actions[draft]", reservedIds);
            if (draftErrors.Count > 0)
            {
                UiThemeApplier.UpdateSemanticForeColor(customActionValidationLabel, UiThemeApplier.ErrorSemanticColor);
                customActionValidationLabel.Text = draftErrors[0].Message;
                return;
            }
        }

        if (listActionError is not null)
        {
            UiThemeApplier.UpdateSemanticForeColor(customActionValidationLabel, UiThemeApplier.ErrorSemanticColor);
            customActionValidationLabel.Text = listActionError.ToString();
            return;
        }

        UiThemeApplier.UpdateSemanticForeColor(customActionValidationLabel, SystemColors.GrayText);
        customActionValidationLabel.Text = customActions.Count == 0
            ? "Add optional Launch or Audio custom actions."
            : "Custom actions are valid.";
    }

    private static string FormatLaunchTarget(ConfigAction action)
    {
        var exe = action.Executable ?? string.Empty;
        var args = LaunchArgumentsCodec.Format(action.Arguments);
        return string.IsNullOrEmpty(args) ? exe : $"{exe} {args}";
    }

    internal static string GetBrowseFileFilter(bool isLaunch) =>
        isLaunch
            ? "Programs and PowerShell Scripts (*.exe;*.ps1)|*.exe;*.ps1|Executables (*.exe)|*.exe|PowerShell Scripts (*.ps1)|*.ps1|All files (*.*)|*.*"
            : "Audio files (*.wav;*.mp3;*.m4a;*.aac;*.wma;*.flac)|*.wav;*.mp3;*.m4a;*.aac;*.wma;*.flac|All files (*.*)|*.*";

    private string? BrowseWithOpenFileDialog(string? currentPath)
    {
        var isLaunch = SelectedCustomActionType == ConfigActionType.Launch;
        using var dialog = new OpenFileDialog
        {
            CheckFileExists = true,
            Multiselect = false,
            Title = isLaunch ? "Select Executable" : "Select Audio File",
            Filter = GetBrowseFileFilter(isLaunch),
        };

        if (!string.IsNullOrWhiteSpace(currentPath))
        {
            var directory = Path.GetDirectoryName(currentPath);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            {
                dialog.InitialDirectory = directory;
            }
        }

        return dialog.ShowDialog(FindForm()) == DialogResult.OK ? dialog.FileName : null;
    }
}
