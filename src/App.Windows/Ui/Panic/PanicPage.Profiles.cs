using System.ComponentModel;
using System.Text;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Panic;

public sealed partial class PanicPage
{
    private void OnProfileSelectionChanged(object? sender, EventArgs e)
    {
        if (suppressProfileInputEvents)
        {
            return;
        }

        var index = SelectedProfileIndex;
        if (index >= 0 && index < profiles.Count)
        {
            PopulateProfileDraftInputs(profiles[index]);
        }

        UpdateProfileButtonStates();
    }

    private void OnProfileNameChanged(object? sender, EventArgs e)
    {
        if (suppressProfileInputEvents)
        {
            return;
        }

        if (!profileIdEditedManually && SelectedProfileIndex < 0)
        {
            suppressProfileInputEvents = true;
            try
            {
                profileIdTextBox.Text = SuggestProfileId(profileNameTextBox.Text);
            }
            finally
            {
                suppressProfileInputEvents = false;
            }
        }

        UpdateProfileButtonStates();
        UpdateProfileValidationLabel(null);
    }

    private void OnProfileIdChanged(object? sender, EventArgs e)
    {
        if (suppressProfileInputEvents)
        {
            return;
        }

        profileIdEditedManually = true;
        UpdateProfileButtonStates();
        UpdateProfileValidationLabel(null);
    }

    private void OnProfileTargetItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (suppressProfileInputEvents)
        {
            return;
        }

        if (IsHandleCreated)
        {
            BeginInvoke(() =>
            {
                if (!IsDisposed && !Disposing)
                {
                    UpdateProfileButtonStates();
                    UpdateProfileValidationLabel(null);
                }
            });
        }
    }

    private void OnAddProfileClicked(object? sender, EventArgs e)
    {
        var draft = ReadProfileDraft(overrideTargetIndex: -1);
        var error = ValidateDraftProfile(draft, excludeIndex: -1);
        if (error is not null)
        {
            UpdateProfileValidationLabel(error, isError: true);
            return;
        }

        profiles.Add(draft);
        RefreshProfilesListView(profiles.Count - 1);
        PopulateProfileDraftInputs(draft);
        UpdateProfileButtonStates();
        UpdateProfileValidationLabel($"Added profile '{draft.Name}'. Save to enable hotkey binding and Tray menu.");
        UpdateDirtyState();
    }

    private void OnUpdateProfileClicked(object? sender, EventArgs e)
    {
        var index = SelectedProfileIndex;
        if (index < 0 || index >= profiles.Count)
        {
            return;
        }

        var draft = ReadProfileDraft(overrideTargetIndex: -1);
        var error = ValidateDraftProfile(draft, excludeIndex: index);
        if (error is not null)
        {
            UpdateProfileValidationLabel(error, isError: true);
            return;
        }

        profiles[index] = draft;
        RefreshProfilesListView(index);
        PopulateProfileDraftInputs(draft);
        UpdateProfileButtonStates();
        UpdateProfileValidationLabel($"Updated profile '{draft.Name}'.");
        UpdateDirtyState();
    }

    private void OnRemoveProfileClicked(object? sender, EventArgs e)
    {
        var index = SelectedProfileIndex;
        if (index < 0 || index >= profiles.Count)
        {
            return;
        }

        var removed = profiles[index];
        profiles.RemoveAt(index);
        var nextIndex = profiles.Count == 0 ? -1 : Math.Min(index, profiles.Count - 1);
        RefreshProfilesListView(nextIndex);
        if (nextIndex >= 0)
        {
            PopulateProfileDraftInputs(profiles[nextIndex]);
        }
        else
        {
            ClearProfileDraftInputs();
        }

        UpdateProfileButtonStates();
        UpdateProfileValidationLabel($"Removed profile '{removed.Name}'.");
        UpdateDirtyState();
    }

    private void OnAddMeetingPresetClicked(object? sender, EventArgs e)
    {
        if (profiles.Count >= ConfigActionCatalog.MaxProfileCount)
        {
            UpdateProfileValidationLabel($"Maximum of {ConfigActionCatalog.MaxProfileCount} profiles reached.", isError: true);
            return;
        }

        var candidateId = "profile.meeting";
        var suffix = 2;
        while (profiles.Any(p => string.Equals(p.Id, candidateId, StringComparison.Ordinal))
            || existingActionIds.Contains(candidateId))
        {
            candidateId = $"profile.meeting-{suffix++}";
        }

        var preset = new ConfigProfile
        {
            Id = candidateId,
            Name = suffix == 2 ? "Meeting Privacy" : $"Meeting Privacy {suffix - 1}",
            Includes = new[]
            {
                ConfigProfileTarget.Mic,
                ConfigProfileTarget.Camera,
                ConfigProfileTarget.Screen,
            },
        };

        profiles.Add(preset);
        RefreshProfilesListView(profiles.Count - 1);
        PopulateProfileDraftInputs(preset);
        UpdateProfileButtonStates();
        UpdateProfileValidationLabel($"Added preset '{preset.Name}' ({preset.Id}). Save to activate.");
        UpdateDirtyState();
    }

    private async void OnRunProfileClicked(object? sender, EventArgs e)
    {
        if (isRunningProfile || IsDisposed)
        {
            return;
        }

        var index = SelectedProfileIndex;
        if (index < 0 || index >= profiles.Count)
        {
            return;
        }

        var selected = profiles[index];
        if (!loadedProfiles.Any(p => string.Equals(p.Id, selected.Id, StringComparison.Ordinal)))
        {
            UpdateProfileValidationLabel("Click Apply or OK first so the host registers this new profile.", isError: true);
            return;
        }

        isRunningProfile = true;
        UpdateProfileButtonStates();
        UpdateProfileValidationLabel($"Running '{selected.Name}'...");

        profileRunCts?.Cancel();
        profileRunCts?.Dispose();
        profileRunCts = new CancellationTokenSource();

        try
        {
            var result = await services.RunActionAsync(selected.Id, "ui", profileRunCts.Token).ConfigureAwait(true);
            if (!IsDisposed && !Disposing)
            {
                var summary = $"{selected.Name}: {result.Status}" +
                    (string.IsNullOrWhiteSpace(result.Message) ? string.Empty : $" — {result.Message}");
                UpdateProfileValidationLabel(summary, isError: result.Status == ActionStatus.Failed);
            }
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed && !Disposing)
            {
                UpdateProfileValidationLabel("Profile run cancelled.");
            }
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !Disposing)
            {
                UpdateProfileValidationLabel($"Profile run failed: {ex.Message}", isError: true);
            }
        }
        finally
        {
            isRunningProfile = false;
            if (!IsDisposed && !Disposing)
            {
                UpdateProfileButtonStates();
            }
        }
    }

    private int SelectedProfileIndex =>
        profilesListView.SelectedIndices.Count > 0 ? profilesListView.SelectedIndices[0] : -1;

    private ConfigProfile ReadProfileDraft(int overrideTargetIndex)
    {
        var targets = new List<ConfigProfileTarget>(ProfileTargetDefinitions.Length);
        for (var i = 0; i < ProfileTargetDefinitions.Length; i++)
        {
            var isChecked = i == overrideTargetIndex
                ? !profileTargetsCheckedList.GetItemChecked(i)
                : profileTargetsCheckedList.GetItemChecked(i);
            if (isChecked)
            {
                targets.Add(ProfileTargetDefinitions[i].Target);
            }
        }

        return new ConfigProfile
        {
            Id = profileIdTextBox.Text.Trim(),
            Name = profileNameTextBox.Text.Trim(),
            Includes = Array.AsReadOnly(targets.ToArray()),
        };
    }

    private string? ValidateDraftProfile(ConfigProfile draft, int excludeIndex)
    {
        if (excludeIndex < 0 && profiles.Count >= ConfigActionCatalog.MaxProfileCount)
        {
            return $"Maximum of {ConfigActionCatalog.MaxProfileCount} profiles reached.";
        }

        if (string.IsNullOrWhiteSpace(draft.Name))
        {
            return "Enter a profile name (e.g. Meeting Privacy).";
        }

        if (draft.Name.Length > ConfigActionCatalog.MaxProfileNameLength)
        {
            return $"Profile name must be at most {ConfigActionCatalog.MaxProfileNameLength} characters.";
        }

        if (string.IsNullOrWhiteSpace(draft.Id) || !ConfigValidationRules.IsValidActionId(draft.Id))
        {
            return $"Action ID {ConfigValidationRules.ActionIdRule}.";
        }

        if (!ConfigActionCatalog.IsProfileActionId(draft.Id))
        {
            return $"Profile action ID must start with '{ConfigActionCatalog.ProfileActionPrefix}' (e.g. profile.meeting).";
        }

        if (ConfigActionCatalog.IsBuiltIn(draft.Id) || existingActionIds.Contains(draft.Id))
        {
            return $"Action ID '{draft.Id}' conflicts with an existing action.";
        }

        for (var i = 0; i < profiles.Count; i++)
        {
            if (i != excludeIndex && string.Equals(profiles[i].Id, draft.Id, StringComparison.Ordinal))
            {
                return $"Profile ID '{draft.Id}' is already in use.";
            }
        }

        if (draft.Includes.Count == 0)
        {
            return "Select at least one target to turn off in this profile.";
        }

        return null;
    }

    private void RefreshProfilesListView(int selectIndex)
    {
        suppressProfileInputEvents = true;
        try
        {
            profilesListView.BeginUpdate();
            profilesListView.Items.Clear();
            foreach (var profile in profiles)
            {
                var item = new ListViewItem(profile.Name);
                item.SubItems.Add(profile.Id);
                item.SubItems.Add(string.Join(", ", profile.Includes));
                profilesListView.Items.Add(item);
            }

            if (selectIndex >= 0 && selectIndex < profilesListView.Items.Count)
            {
                profilesListView.Items[selectIndex].Selected = true;
            }
        }
        finally
        {
            profilesListView.EndUpdate();
            suppressProfileInputEvents = false;
        }

        RefreshAutoProfileChoices();
    }

    private void PopulateProfileDraftInputs(ConfigProfile profile)
    {
        suppressProfileInputEvents = true;
        try
        {
            profileNameTextBox.Text = profile.Name;
            profileIdTextBox.Text = profile.Id;
            profileIdEditedManually = true;

            var targetSet = new HashSet<ConfigProfileTarget>(profile.Includes);
            for (var i = 0; i < ProfileTargetDefinitions.Length; i++)
            {
                profileTargetsCheckedList.SetItemChecked(i, targetSet.Contains(ProfileTargetDefinitions[i].Target));
            }
        }
        finally
        {
            suppressProfileInputEvents = false;
        }
    }

    private void ClearProfileDraftInputs()
    {
        suppressProfileInputEvents = true;
        try
        {
            profileNameTextBox.Text = string.Empty;
            profileIdTextBox.Text = string.Empty;
            profileIdEditedManually = false;
            for (var i = 0; i < ProfileTargetDefinitions.Length; i++)
            {
                profileTargetsCheckedList.SetItemChecked(i, false);
            }
        }
        finally
        {
            suppressProfileInputEvents = false;
        }
    }

    private void UpdateProfileButtonStates()
    {
        var selectedIndex = SelectedProfileIndex;
        var hasSelection = selectedIndex >= 0 && selectedIndex < profiles.Count;
        updateProfileButton.Enabled = hasSelection;
        removeProfileButton.Enabled = hasSelection;
        runProfileButton.Enabled = hasSelection && !isRunningProfile;
    }

    private void UpdateProfileValidationLabel(string? message, bool isError = false)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            UiThemeApplier.UpdateSemanticForeColor(profileValidationLabel, SystemColors.GrayText);
            profileValidationLabel.Text = profiles.Count == 0
                ? "No custom profiles configured yet."
                : $"{profiles.Count} profile(s) configured.";
            return;
        }

        UiThemeApplier.UpdateSemanticForeColor(
            profileValidationLabel,
            isError ? UiThemeApplier.ErrorSemanticColor : SystemColors.GrayText);
        profileValidationLabel.Text = message;
    }

    private static string SuggestProfileId(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(ConfigActionCatalog.ProfileActionPrefix);
        var lastWasDash = false;
        foreach (var ch in name.Trim())
        {
            var lower = char.ToLowerInvariant(ch);
            if ((lower >= 'a' && lower <= 'z') || (lower >= '0' && lower <= '9'))
            {
                sb.Append(lower);
                lastWasDash = false;
            }
            else if (!lastWasDash && sb.Length > ConfigActionCatalog.ProfileActionPrefix.Length)
            {
                sb.Append('-');
                lastWasDash = true;
            }

            if (sb.Length >= ConfigActionCatalog.MaxActionIdLength)
            {
                break;
            }
        }

        var result = sb.ToString().TrimEnd('-');
        return result.Length > ConfigActionCatalog.ProfileActionPrefix.Length ? result : string.Empty;
    }
}
