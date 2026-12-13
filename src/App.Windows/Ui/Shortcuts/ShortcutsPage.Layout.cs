using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

public sealed partial class ShortcutsPage
{
    private void InitializeLayout()
    {
        toolTip = new ToolTip();

        SuspendLayout();
        UiFactory.EnableDoubleBuffering(this);

        var rootLayout = new StackPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0, 0, 4, 0),
        };
        rootLayout.SuspendLayout();

        // --- Section 1: Hotkey Triggers ---
        var triggersGroup = new SectionGroupBox
        {
            Text = "Hotkey Triggers",
            Padding = new Padding(8, 5, 8, 6),
            Margin = new Padding(0),
            MinimumSize = new Size(0, 312),
        };
        triggersGroup.SuspendLayout();

        var triggersLayout = new StackPanel
        {
            Spacing = 4,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        triggersLayout.SuspendLayout();

        triggersListView = new ListView
        {
            View = System.Windows.Forms.View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            MinimumSize = new Size(200, 62),
            AccessibleName = "Triggers list",
            TabIndex = 0,
        };
        UiFactory.EnableDoubleBuffering(triggersListView);
        triggersListView.Columns.Add("Hotkey", 170);
        triggersListView.Columns.Add("Action", 220);
        triggersListView.Columns.Add("Status", 240);
        triggersListView.SelectedIndexChanged += OnTriggerSelectionChanged;

        var triggerEditorLayout = new StackPanel
        {
            Spacing = 4,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        triggerEditorLayout.SuspendLayout();

        var triggerRow1 = new RowPanel
        {
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        triggerRow1.SuspendLayout();

        var triggerRow2 = new RowPanel
        {
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        triggerRow2.SuspendLayout();

        var triggerLabelMin = new Size(82, 0);

        var hotkeyLabel = UiFactory.Label("Hotkey:");
        hotkeyLabel.MinimumSize = triggerLabelMin;

        hotkeyCaptureBox = new HotkeyCaptureBox
        {
            AccessibleName = "Trigger hotkey",
            TabIndex = 1,
            Margin = new Padding(0, 0, 6, 0),
        };
        hotkeyCaptureBox.HotkeyTextChanged += OnTriggerInputChanged;
        hotkeyCaptureBox.RecordingChanged += OnTriggerInputChanged;
        hotkeyCaptureBox.CaptureErrorChanged += OnTriggerInputChanged;

        var triggerActionLabel = UiFactory.Label("Action:");

        triggerActionComboBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FormattingEnabled = true,
            AccessibleName = "Trigger action",
            TabIndex = 2,
            Margin = new Padding(0, 0, 6, 0),
        };
        triggerActionComboBox.Format += OnTriggerActionFormat;
        triggerActionComboBox.SelectedIndexChanged += OnTriggerActionSelectionChanged;

        triggerActionModeLabel = UiFactory.Label("Mode:");

        triggerActionModeComboBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FormattingEnabled = true,
            AccessibleName = "Trigger action mode",
            Width = 96,
            MinimumSize = new Size(88, 0),
            TabIndex = 3,
        };
        triggerActionModeComboBox.Format += static (_, e) =>
        {
            if (e.ListItem is ConfigActionVerb verb)
            {
                e.Value = FormatActionModeDisplay(verb);
            }
        };
        triggerActionModeComboBox.Items.Add(ConfigActionVerb.Toggle);
        triggerActionModeComboBox.Items.Add(ConfigActionVerb.Off);
        triggerActionModeComboBox.Items.Add(ConfigActionVerb.On);
        triggerActionModeComboBox.SelectedItem = ConfigActionVerb.Toggle;
        triggerActionModeComboBox.SelectedIndexChanged += OnTriggerActionSelectionChanged;

        triggerRow1.Controls.Add(hotkeyLabel);
        triggerRow1.Controls.Add(hotkeyCaptureBox);
        triggerRow1.Controls.Add(triggerActionLabel);
        triggerRow1.Controls.Add(triggerActionComboBox);
        triggerRow1.Controls.Add(triggerActionModeLabel);
        triggerRow1.Controls.Add(triggerActionModeComboBox);
        triggerRow1.SetFillWeight(hotkeyCaptureBox, 0.56f);
        triggerRow1.SetFillWeight(triggerActionComboBox, 0.44f);

        triggerDeviceLabel = UiFactory.Label("Target device:");
        triggerDeviceLabel.MinimumSize = triggerLabelMin;

        triggerDeviceComboBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Trigger target device",
            TabIndex = 4,
        };
        triggerDeviceComboBox.SelectedIndexChanged += OnTriggerActionDeviceChanged;

        triggerRow2.Controls.Add(triggerDeviceLabel);
        triggerRow2.Controls.Add(triggerDeviceComboBox);
        triggerRow2.SetFillWeight(triggerDeviceComboBox, 1f);

        addTriggerButton = UiFactory.Button("Add", "Add trigger", OnAddTriggerClicked, new Size(70, 26), Padding.Empty, tabIndex: 4);
        updateTriggerButton = UiFactory.Button("Update", "Update trigger", OnUpdateTriggerClicked, new Size(70, 26), Padding.Empty, tabIndex: 5);
        updateTriggerButton.Enabled = false;
        removeTriggerButton = UiFactory.Button("Remove", "Remove trigger", OnRemoveTriggerClicked, new Size(74, 26), Padding.Empty, tabIndex: 6);
        removeTriggerButton.Enabled = false;
        clearTriggerButton = UiFactory.Button("Clear", "Clear trigger inputs", OnClearTriggerClicked, new Size(70, 26), new Padding(0, 0, 6, 0), tabIndex: 7);
        previewActionButton = UiFactory.Button("Preview / Test", "Preview trigger action", OnPreviewActionClicked, new Size(104, 26), Padding.Empty, tabIndex: 8);
        previewActionButton.AccessibleDescription = "Runs the selected action directly (does not simulate pressing the shortcut key).";
        previewActionButton.Enabled = false;
        toolTip.SetToolTip(
            previewActionButton,
            "Runs the selected action directly (does not simulate pressing the shortcut key).");

        var triggerButtonsRow = new RowPanel
        {
            Wrap = true,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        triggerButtonsRow.SuspendLayout();
        triggerButtonsRow.Controls.Add(addTriggerButton);
        triggerButtonsRow.Controls.Add(updateTriggerButton);
        triggerButtonsRow.Controls.Add(removeTriggerButton);
        triggerButtonsRow.Controls.Add(clearTriggerButton);
        triggerButtonsRow.Controls.Add(previewActionButton);

        triggerEditorLayout.Controls.Add(triggerRow1);
        triggerEditorLayout.Controls.Add(triggerRow2);
        triggerEditorLayout.Controls.Add(triggerButtonsRow);

        triggerValidationLabel = UiFactory.Label(
            string.Empty,
            foreColor: SystemColors.ControlText,
            accessibleName: "Trigger validation status");

        conflictWarningLabel = UiFactory.Label(
            string.Empty,
            foreColor: SystemColors.ControlText,
            accessibleName: "Hotkey conflict warnings");

        previewResultLabel = UiFactory.Label(
            string.Empty,
            foreColor: SystemColors.GrayText,
            accessibleName: "Action test result");

        triggersLayout.Controls.Add(triggersListView);
        triggersLayout.Controls.Add(triggerEditorLayout);
        triggersLayout.Controls.Add(triggerValidationLabel);
        triggersLayout.Controls.Add(conflictWarningLabel);
        triggersLayout.Controls.Add(previewResultLabel);
        triggersLayout.FillChild = triggersListView;

        triggersGroup.Controls.Add(triggersLayout);

        // --- Section 2: Custom Actions (Launch & Audio) ---
        var actionsGroup = new SectionGroupBox
        {
            Text = "Custom Actions (Launch & Audio)",
            Padding = new Padding(8, 5, 8, 6),
            Margin = new Padding(0),
            MinimumSize = new Size(0, 238),
        };
        actionsGroup.SuspendLayout();

        var actionsLayout = new StackPanel
        {
            Spacing = 4,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        actionsLayout.SuspendLayout();

        customActionsListView = new ListView
        {
            View = System.Windows.Forms.View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            MinimumSize = new Size(200, 56),
            AccessibleName = "Custom actions list",
            TabIndex = 8,
        };
        UiFactory.EnableDoubleBuffering(customActionsListView);
        customActionsListView.Columns.Add("ID", 170);
        customActionsListView.Columns.Add("Type", 90);
        customActionsListView.Columns.Add("Target", 420);
        customActionsListView.SelectedIndexChanged += OnCustomActionSelectionChanged;

        var actionEditorLayout = new StackPanel
        {
            Spacing = 4,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        actionEditorLayout.SuspendLayout();

        var actionRow1 = new RowPanel
        {
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        actionRow1.SuspendLayout();

        var actionRow2 = new RowPanel
        {
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        actionRow2.SuspendLayout();

        var actionLeftLabelMin = new Size(76, 0);
        var actionRightLabelMin = new Size(72, 0);

        var actionIdLabel = UiFactory.Label("Action ID:");
        actionIdLabel.MinimumSize = actionLeftLabelMin;

        actionIdTextBox = new TextBox
        {
            PlaceholderText = "e.g. launch.notepad or audio.notify",
            AccessibleName = "Custom action id",
            TabIndex = 9,
            Margin = new Padding(0, 0, 6, 0),
        };
        actionIdTextBox.TextChanged += OnCustomActionInputChanged;

        var actionTypeLabel = UiFactory.Label("Type:");
        actionTypeLabel.MinimumSize = actionRightLabelMin;

        actionTypeComboBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Custom action type",
            TabIndex = 10,
        };
        actionTypeComboBox.Items.Add(ConfigActionType.Launch);
        actionTypeComboBox.Items.Add(ConfigActionType.Audio);
        actionTypeComboBox.SelectedIndex = 0;
        actionTypeComboBox.SelectedIndexChanged += OnCustomActionTypeChanged;

        actionRow1.Controls.Add(actionIdLabel);
        actionRow1.Controls.Add(actionIdTextBox);
        actionRow1.Controls.Add(actionTypeLabel);
        actionRow1.Controls.Add(actionTypeComboBox);
        actionRow1.SetFillWeight(actionIdTextBox, 0.55f);
        actionRow1.SetFillWeight(actionTypeComboBox, 0.45f);

        actionPathLabel = UiFactory.Label("Executable:");
        actionPathLabel.MinimumSize = actionLeftLabelMin;

        var pathWithBrowseLayout = new RowPanel
        {
            Spacing = 6,
            Margin = new Padding(0, 0, 6, 0),
            Padding = new Padding(0),
        };
        pathWithBrowseLayout.SuspendLayout();

        actionPathTextBox = new TextBox
        {
            PlaceholderText = @"C:\Windows\System32\notepad.exe",
            AccessibleName = "Custom action path",
            TabIndex = 11,
        };
        actionPathTextBox.TextChanged += OnCustomActionInputChanged;

        browseFileButton = UiFactory.Button("Browse...", "Browse action file", OnBrowseFileClicked, new Size(78, 25), Padding.Empty, tabIndex: 12);

        pathWithBrowseLayout.Controls.Add(actionPathTextBox);
        pathWithBrowseLayout.Controls.Add(browseFileButton);
        pathWithBrowseLayout.SetFillWeight(actionPathTextBox, 1f);

        var actionArgsLabel = UiFactory.Label("Arguments:");
        actionArgsLabel.MinimumSize = actionRightLabelMin;

        actionArgumentsTextBox = new TextBox
        {
            PlaceholderText = "Optional (e.g. --profile work)",
            AccessibleName = "Custom action arguments",
            TabIndex = 13,
        };
        actionArgumentsTextBox.TextChanged += OnCustomActionInputChanged;

        actionRow2.Controls.Add(actionPathLabel);
        actionRow2.Controls.Add(pathWithBrowseLayout);
        actionRow2.Controls.Add(actionArgsLabel);
        actionRow2.Controls.Add(actionArgumentsTextBox);
        actionRow2.SetFillWeight(pathWithBrowseLayout, 0.55f);
        actionRow2.SetFillWeight(actionArgumentsTextBox, 0.45f);

        addActionButton = UiFactory.Button("Add", "Add custom action", OnAddCustomActionClicked, new Size(70, 26), Padding.Empty, tabIndex: 14);
        updateActionButton = UiFactory.Button("Update", "Update custom action", OnUpdateCustomActionClicked, new Size(70, 26), Padding.Empty, tabIndex: 15);
        updateActionButton.Enabled = false;
        removeActionButton = UiFactory.Button("Remove", "Remove custom action", OnRemoveCustomActionClicked, new Size(74, 26), Padding.Empty, tabIndex: 16);
        removeActionButton.Enabled = false;

        var actionButtonsRow = new RowPanel
        {
            Wrap = true,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        actionButtonsRow.SuspendLayout();
        actionButtonsRow.Controls.Add(addActionButton);
        actionButtonsRow.Controls.Add(updateActionButton);
        actionButtonsRow.Controls.Add(removeActionButton);

        actionEditorLayout.Controls.Add(actionRow1);
        actionEditorLayout.Controls.Add(actionRow2);
        actionEditorLayout.Controls.Add(actionButtonsRow);

        customActionValidationLabel = UiFactory.Label(
            string.Empty,
            foreColor: SystemColors.ControlText,
            accessibleName: "Custom action validation status");

        actionsLayout.Controls.Add(customActionsListView);
        actionsLayout.Controls.Add(actionEditorLayout);
        actionsLayout.Controls.Add(customActionValidationLabel);
        actionsLayout.FillChild = customActionsListView;

        actionsGroup.Controls.Add(actionsLayout);

        rootLayout.Controls.Add(triggersGroup);
        rootLayout.Controls.Add(actionsGroup);
        rootLayout.SetFillWeight(triggersGroup, 0.54f);
        rootLayout.SetFillWeight(actionsGroup, 0.46f);
        Controls.Add(rootLayout);

        RefreshActionSelector(preferredSelection: DefaultSelectedActionId);
        SyncCustomActionTypeUi();
        UpdateTriggerValidationAndConflicts();
        UpdateCustomActionValidation();
        UpdateButtonStates();

        UiFactory.ResumeLayoutRecursive(this, performLayout: false);
    }
}
