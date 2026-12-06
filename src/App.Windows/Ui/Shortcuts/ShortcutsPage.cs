using DeviceControl.App.Windows.Ui.Devices;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

public sealed partial class ShortcutsPage : SettingsPageBase
{
    private readonly ISettingsHostServices services;
    private readonly Func<string?, string?> browseFile;

    private readonly List<ConfigAction> preservedNonCustomActions = new();
    private readonly List<string> profileActionIds = new();
    private readonly List<ShortcutsValidation.CustomActionDraft> customActions = new();
    private readonly List<ConfigTrigger> triggers = new();

    private ListView triggersListView = null!;
    private HotkeyCaptureBox hotkeyCaptureBox = null!;
    private ComboBox triggerActionComboBox = null!;
    private Label triggerActionModeLabel = null!;
    private ComboBox triggerActionModeComboBox = null!;
    private Label triggerDeviceLabel = null!;
    private ComboBox triggerDeviceComboBox = null!;
    private Button addTriggerButton = null!;
    private Button updateTriggerButton = null!;
    private Button removeTriggerButton = null!;
    private Button clearTriggerButton = null!;
    private Button previewActionButton = null!;
    private Label triggerValidationLabel = null!;
    private Label conflictWarningLabel = null!;
    private Label previewResultLabel = null!;
    private ToolTip toolTip = null!;

    private ListView customActionsListView = null!;
    private TextBox actionIdTextBox = null!;
    private ComboBox actionTypeComboBox = null!;
    private Label actionPathLabel = null!;
    private TextBox actionPathTextBox = null!;
    private Button browseFileButton = null!;
    private TextBox actionArgumentsTextBox = null!;
    private Button addActionButton = null!;
    private Button updateActionButton = null!;
    private Button removeActionButton = null!;
    private Label customActionValidationLabel = null!;

    private CancellationTokenSource? previewCts;
    private CancellationTokenSource? hardwareProbeCts;
    private HardwareInventorySnapshot latestHardwareSnapshot = HardwareInventorySnapshot.Empty;
    private bool isPreviewRunning;
    private bool synchronizingSelection;
    private bool hasDraftExternalConflict;
    private string? lastConflictQueryKey;
    private ConflictCheckSnapshot? lastConflictSnapshot;

    public ShortcutsPage(ISettingsHostServices services, Func<string?, string?>? browseFile = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;
        this.browseFile = browseFile ?? BrowseWithOpenFileDialog;

        InitializeLayout();
    }

    public override string PageId => "shortcuts";

    public override string Title => "Shortcuts";

    public override int SortOrder => 20;

    public override void LoadFromConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        ExecuteLoad(() =>
        {
            hotkeyCaptureBox.SetRecording(false);

            preservedNonCustomActions.Clear();
            profileActionIds.Clear();
            customActions.Clear();
            foreach (var action in document.Actions)
            {
                if (action.Type is ConfigActionType.Launch or ConfigActionType.Audio)
                {
                    customActions.Add(new ShortcutsValidation.CustomActionDraft(action, ArgumentsParseError: null));
                }
                else
                {
                    preservedNonCustomActions.Add(action);
                }
            }

            foreach (var profile in document.GetProfiles())
            {
                if (!string.IsNullOrWhiteSpace(profile.Id))
                {
                    profileActionIds.Add(profile.Id);
                }
            }

            triggers.Clear();
            foreach (var trigger in document.Triggers)
            {
                triggers.Add(trigger);
            }

            RefreshCustomActionsListView(selectIndex: customActions.Count > 0 ? 0 : -1);
            RefreshActionSelector(preferredSelection: triggers.Count > 0
                ? triggers[0].Action
                : DefaultSelectedActionId);
            RefreshTriggersListView(selectIndex: triggers.Count > 0 ? 0 : -1);

            if (triggers.Count == 0)
            {
                hotkeyCaptureBox.HotkeyText = string.Empty;
            }

            if (customActions.Count == 0)
            {
                ClearCustomActionInputs();
            }

            previewResultLabel.Text = string.Empty;
            InvalidateConflictCache();
            UpdateTriggerValidationAndConflicts();
            UpdateCustomActionValidation();
            UpdateButtonStates();
        });
    }

    public override IReadOnlyList<ConfigError> ValidatePage()
    {
        InvalidateConflictCache();
        var baseErrors = ShortcutsValidation.ValidateAll(customActions, preservedNonCustomActions, triggers, profileActionIds);
        var conflictErrors = CheckTriggerListConflicts();
        if (conflictErrors.Count == 0)
        {
            return baseErrors;
        }

        var combined = new List<ConfigError>(baseErrors.Count + conflictErrors.Count);
        combined.AddRange(baseErrors);
        combined.AddRange(conflictErrors);
        return combined;
    }

    public override ConfigDocument ApplyToConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var mergedActions = new List<ConfigAction>(preservedNonCustomActions.Count + customActions.Count);
        mergedActions.AddRange(preservedNonCustomActions);

        foreach (var custom in customActions)
        {
            mergedActions.Add(custom.Action);
        }

        var nextTriggers = new List<ConfigTrigger>(triggers.Count);
        foreach (var trigger in triggers)
        {
            nextTriggers.Add(new ConfigTrigger
            {
                Hotkey = trigger.Hotkey,
                Action = trigger.Action,
            });
        }

        return document with
        {
            Actions = mergedActions.ToArray(),
            Triggers = nextTriggers.ToArray(),
        };
    }

    public override void OnNavigatedTo()
    {
        base.OnNavigatedTo();
        InvalidateConflictCache();
        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
        _ = RefreshHardwareTargetsAsync();
    }

    public override void OnNavigatedFrom()
    {
        CancelHardwareProbe();
        base.OnNavigatedFrom();
        hotkeyCaptureBox.SetRecording(false);
    }

    public void SelectTrigger(int index)
    {
        SelectListViewRow(triggersListView, index);
        if (!triggersListView.IsHandleCreated)
        {
            OnTriggerSelectionChanged(triggersListView, EventArgs.Empty);
        }
    }

    public void SelectCustomAction(int index)
    {
        SelectListViewRow(customActionsListView, index);
        if (!customActionsListView.IsHandleCreated)
        {
            OnCustomActionSelectionChanged(customActionsListView, EventArgs.Empty);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            previewCts?.Cancel();
            previewCts?.Dispose();
            previewCts = null;
            CancelHardwareProbe();

            triggersListView.SelectedIndexChanged -= OnTriggerSelectionChanged;
            hotkeyCaptureBox.HotkeyTextChanged -= OnTriggerInputChanged;
            hotkeyCaptureBox.RecordingChanged -= OnTriggerInputChanged;
            hotkeyCaptureBox.CaptureErrorChanged -= OnTriggerInputChanged;
            triggerActionComboBox.SelectedIndexChanged -= OnTriggerActionSelectionChanged;
            triggerActionModeComboBox.SelectedIndexChanged -= OnTriggerActionSelectionChanged;
            triggerDeviceComboBox.SelectedIndexChanged -= OnTriggerActionDeviceChanged;
            addTriggerButton.Click -= OnAddTriggerClicked;
            updateTriggerButton.Click -= OnUpdateTriggerClicked;
            removeTriggerButton.Click -= OnRemoveTriggerClicked;
            clearTriggerButton.Click -= OnClearTriggerClicked;
            previewActionButton.Click -= OnPreviewActionClicked;
            toolTip.Dispose();

            customActionsListView.SelectedIndexChanged -= OnCustomActionSelectionChanged;
            actionIdTextBox.TextChanged -= OnCustomActionInputChanged;
            actionTypeComboBox.SelectedIndexChanged -= OnCustomActionTypeChanged;
            actionPathTextBox.TextChanged -= OnCustomActionInputChanged;
            browseFileButton.Click -= OnBrowseFileClicked;
            actionArgumentsTextBox.TextChanged -= OnCustomActionInputChanged;
            addActionButton.Click -= OnAddCustomActionClicked;
            updateActionButton.Click -= OnUpdateCustomActionClicked;
            removeActionButton.Click -= OnRemoveCustomActionClicked;
        }

        base.Dispose(disposing);
    }

    private int SelectedTriggerIndex => GetSelectedIndex(triggersListView);

    private int SelectedCustomActionIndex => GetSelectedIndex(customActionsListView);

    private static int GetSelectedIndex(ListView listView)
    {
        if (listView.SelectedIndices.Count > 0)
        {
            return listView.SelectedIndices[0];
        }

        for (var i = 0; i < listView.Items.Count; i++)
        {
            if (listView.Items[i].Selected)
            {
                return i;
            }
        }

        return -1;
    }

    private static void SelectListViewRow(ListView listView, int index)
    {
        for (var i = 0; i < listView.Items.Count; i++)
        {
            var shouldSelect = i == index;
            if (listView.Items[i].Selected != shouldSelect)
            {
                listView.Items[i].Selected = shouldSelect;
            }
        }
    }

    private void UpdateButtonStates()
    {
        var selectedIndex = SelectedTriggerIndex;
        var triggerSelected = selectedIndex >= 0 && selectedIndex < triggers.Count;
        addTriggerButton.Enabled = CanCommitTriggerDraft(excludeTriggerIndex: -1, checkExternalConflictLive: false);
        updateTriggerButton.Enabled =
            triggerSelected &&
            CanCommitTriggerDraft(excludeTriggerIndex: selectedIndex, checkExternalConflictLive: false);
        removeTriggerButton.Enabled = triggerSelected;
        previewActionButton.Enabled = !isPreviewRunning && !string.IsNullOrWhiteSpace(GetSelectedActionIdForPreview());

        var customSelected = SelectedCustomActionIndex >= 0 && SelectedCustomActionIndex < customActions.Count;
        updateActionButton.Enabled = customSelected;
        removeActionButton.Enabled = customSelected;
    }

    private HashSet<string> BuildKnownActionIdSet()
    {
        var known = new HashSet<string>(ConfigActionCatalog.BuiltInActionIds, StringComparer.Ordinal);
        foreach (var action in preservedNonCustomActions)
        {
            if (!string.IsNullOrEmpty(action.Id))
            {
                known.Add(action.Id);
            }
        }

        foreach (var profileId in profileActionIds)
        {
            if (!string.IsNullOrWhiteSpace(profileId))
            {
                known.Add(profileId);
            }
        }

        foreach (var draft in customActions)
        {
            if (!string.IsNullOrEmpty(draft.Action.Id))
            {
                known.Add(draft.Action.Id);
            }
        }

        return known;
    }

    private HashSet<string> BuildReservedNonCustomIdSet()
    {
        var reserved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var action in preservedNonCustomActions)
        {
            if (!string.IsNullOrEmpty(action.Id))
            {
                reserved.Add(action.Id);
            }
        }

        foreach (var profileId in profileActionIds)
        {
            if (!string.IsNullOrWhiteSpace(profileId))
            {
                reserved.Add(profileId);
            }
        }

        return reserved;
    }
}
