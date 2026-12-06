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
        AutoScroll = true;

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            MinimumSize = new Size(460, 440),
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 54F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 46F));

        // --- Section 1: Hotkey Triggers ---
        var triggersGroup = new GroupBox
        {
            Text = "Hotkey Triggers",
            Dock = DockStyle.Fill,
            Padding = new Padding(8),
            Margin = new Padding(0, 0, 0, 8),
            ForeColor = SystemColors.ControlText,
        };

        var triggersLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        triggersLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        triggersLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        triggersLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        triggersLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        triggersLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        triggersLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        triggersListView = new ListView
        {
            Dock = DockStyle.Fill,
            View = System.Windows.Forms.View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            MinimumSize = new Size(200, 90),
            AccessibleName = "Triggers list",
            TabIndex = 0,
        };
        triggersListView.Columns.Add("Hotkey", 170);
        triggersListView.Columns.Add("Action", 220);
        triggersListView.Columns.Add("Status", 240);
        triggersListView.SelectedIndexChanged += OnTriggerSelectionChanged;

        var triggerEditorLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 6,
            RowCount = 3,
            Margin = new Padding(0, 6, 0, 4),
            Padding = new Padding(0),
        };
        triggerEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        triggerEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56F));
        triggerEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        triggerEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44F));
        triggerEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        triggerEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        triggerEditorLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        triggerEditorLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        triggerEditorLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var hotkeyLabel = new Label
        {
            Text = "Hotkey:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };

        hotkeyCaptureBox = new HotkeyCaptureBox
        {
            Dock = DockStyle.Fill,
            AccessibleName = "Trigger hotkey",
            TabIndex = 1,
            Margin = new Padding(0, 0, 10, 4),
        };
        hotkeyCaptureBox.HotkeyTextChanged += OnTriggerInputChanged;
        hotkeyCaptureBox.RecordingChanged += OnTriggerInputChanged;
        hotkeyCaptureBox.CaptureErrorChanged += OnTriggerInputChanged;

        var triggerActionLabel = new Label
        {
            Text = "Action:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };

        triggerActionComboBox = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FormattingEnabled = true,
            AccessibleName = "Trigger action",
            TabIndex = 2,
            Margin = new Padding(0, 0, 0, 4),
        };
        triggerActionComboBox.Format += OnTriggerActionFormat;
        triggerActionComboBox.SelectedIndexChanged += OnTriggerActionSelectionChanged;

        triggerActionModeLabel = new Label
        {
            Text = "Mode:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(10, 6, 6, 4),
        };

        triggerActionModeComboBox = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FormattingEnabled = true,
            AccessibleName = "Trigger action mode",
            Width = 96,
            MinimumSize = new Size(88, 0),
            TabIndex = 3,
            Margin = new Padding(0, 0, 0, 4),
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

        triggerDeviceLabel = new Label
        {
            Text = "Target device:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };

        triggerDeviceComboBox = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Trigger target device",
            TabIndex = 4,
            Margin = new Padding(0, 0, 0, 4),
        };
        triggerDeviceComboBox.SelectedIndexChanged += OnTriggerActionDeviceChanged;

        addTriggerButton = new Button
        {
            Text = "Add",
            AccessibleName = "Add trigger",
            AutoSize = true,
            MinimumSize = new Size(70, 26),
            TabIndex = 4,
            Margin = new Padding(0, 0, 6, 0),
        };
        addTriggerButton.Click += OnAddTriggerClicked;

        updateTriggerButton = new Button
        {
            Text = "Update",
            AccessibleName = "Update trigger",
            AutoSize = true,
            MinimumSize = new Size(70, 26),
            TabIndex = 5,
            Enabled = false,
            Margin = new Padding(0, 0, 6, 0),
        };
        updateTriggerButton.Click += OnUpdateTriggerClicked;

        removeTriggerButton = new Button
        {
            Text = "Remove",
            AccessibleName = "Remove trigger",
            AutoSize = true,
            MinimumSize = new Size(74, 26),
            TabIndex = 6,
            Enabled = false,
            Margin = new Padding(0, 0, 6, 0),
        };
        removeTriggerButton.Click += OnRemoveTriggerClicked;

        clearTriggerButton = new Button
        {
            Text = "Clear",
            AccessibleName = "Clear trigger inputs",
            AutoSize = true,
            MinimumSize = new Size(70, 26),
            TabIndex = 7,
            Margin = new Padding(0, 0, 12, 0),
        };
        clearTriggerButton.Click += OnClearTriggerClicked;

        previewActionButton = new Button
        {
            Text = "Preview / Test",
            AccessibleName = "Preview trigger action",
            AccessibleDescription = "Runs the selected action directly (does not simulate pressing the shortcut key).",
            AutoSize = true,
            MinimumSize = new Size(104, 26),
            TabIndex = 8,
            Enabled = false,
            Margin = new Padding(0),
        };
        previewActionButton.Click += OnPreviewActionClicked;
        toolTip.SetToolTip(
            previewActionButton,
            "Runs the selected action directly (does not simulate pressing the shortcut key).");

        var triggerButtonsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 0),
            Padding = new Padding(0),
        };
        triggerButtonsFlow.Controls.Add(addTriggerButton);
        triggerButtonsFlow.Controls.Add(updateTriggerButton);
        triggerButtonsFlow.Controls.Add(removeTriggerButton);
        triggerButtonsFlow.Controls.Add(clearTriggerButton);
        triggerButtonsFlow.Controls.Add(previewActionButton);

        triggerEditorLayout.Controls.Add(hotkeyLabel, 0, 0);
        triggerEditorLayout.Controls.Add(hotkeyCaptureBox, 1, 0);
        triggerEditorLayout.Controls.Add(triggerActionLabel, 2, 0);
        triggerEditorLayout.Controls.Add(triggerActionComboBox, 3, 0);
        triggerEditorLayout.Controls.Add(triggerActionModeLabel, 4, 0);
        triggerEditorLayout.Controls.Add(triggerActionModeComboBox, 5, 0);
        triggerEditorLayout.Controls.Add(triggerDeviceLabel, 0, 1);
        triggerEditorLayout.Controls.Add(triggerDeviceComboBox, 1, 1);
        triggerEditorLayout.SetColumnSpan(triggerDeviceComboBox, 5);
        triggerEditorLayout.Controls.Add(triggerButtonsFlow, 0, 2);
        triggerEditorLayout.SetColumnSpan(triggerButtonsFlow, 6);

        triggerValidationLabel = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = SystemColors.ControlText,
            AccessibleName = "Trigger validation status",
            Margin = new Padding(0, 2, 0, 2),
        };

        conflictWarningLabel = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = SystemColors.ControlText,
            AccessibleName = "Hotkey conflict warnings",
            Margin = new Padding(0, 2, 0, 2),
        };

        previewResultLabel = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = SystemColors.GrayText,
            AccessibleName = "Action test result",
            Margin = new Padding(0, 2, 0, 0),
        };

        triggersLayout.Controls.Add(triggersListView, 0, 0);
        triggersLayout.Controls.Add(triggerEditorLayout, 0, 1);
        triggersLayout.Controls.Add(triggerValidationLabel, 0, 2);
        triggersLayout.Controls.Add(conflictWarningLabel, 0, 3);
        triggersLayout.Controls.Add(previewResultLabel, 0, 4);

        triggersGroup.Controls.Add(triggersLayout);

        // --- Section 2: Custom Actions (Launch & Audio) ---
        var actionsGroup = new GroupBox
        {
            Text = "Custom Actions (Launch & Audio)",
            Dock = DockStyle.Fill,
            Padding = new Padding(8),
            Margin = new Padding(0),
            ForeColor = SystemColors.ControlText,
        };

        var actionsLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        actionsLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        actionsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        actionsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        actionsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        customActionsListView = new ListView
        {
            Dock = DockStyle.Fill,
            View = System.Windows.Forms.View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            MinimumSize = new Size(200, 72),
            AccessibleName = "Custom actions list",
            TabIndex = 8,
        };
        customActionsListView.Columns.Add("ID", 170);
        customActionsListView.Columns.Add("Type", 90);
        customActionsListView.Columns.Add("Target", 420);
        customActionsListView.SelectedIndexChanged += OnCustomActionSelectionChanged;

        var actionEditorLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 5,
            RowCount = 3,
            Margin = new Padding(0, 6, 0, 4),
            Padding = new Padding(0),
        };
        actionEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actionEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55F));
        actionEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actionEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45F));
        actionEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actionEditorLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        actionEditorLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        actionEditorLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var actionIdLabel = new Label
        {
            Text = "Action ID:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };

        actionIdTextBox = new TextBox
        {
            Dock = DockStyle.Fill,
            PlaceholderText = "e.g. launch.notepad or audio.notify",
            AccessibleName = "Custom action id",
            TabIndex = 9,
            Margin = new Padding(0, 0, 10, 4),
        };
        actionIdTextBox.TextChanged += OnCustomActionInputChanged;

        var actionTypeLabel = new Label
        {
            Text = "Type:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };

        actionTypeComboBox = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Custom action type",
            TabIndex = 10,
            Margin = new Padding(0, 0, 0, 4),
        };
        actionTypeComboBox.Items.Add(ConfigActionType.Launch);
        actionTypeComboBox.Items.Add(ConfigActionType.Audio);
        actionTypeComboBox.SelectedIndex = 0;
        actionTypeComboBox.SelectedIndexChanged += OnCustomActionTypeChanged;

        actionPathLabel = new Label
        {
            Text = "Executable:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };

        actionPathTextBox = new TextBox
        {
            Dock = DockStyle.Fill,
            PlaceholderText = @"C:\Windows\System32\notepad.exe",
            AccessibleName = "Custom action path",
            TabIndex = 11,
            Margin = new Padding(0, 0, 6, 4),
        };
        actionPathTextBox.TextChanged += OnCustomActionInputChanged;

        browseFileButton = new Button
        {
            Text = "Browse...",
            AccessibleName = "Browse action file",
            AutoSize = true,
            MinimumSize = new Size(78, 25),
            TabIndex = 12,
            Margin = new Padding(0, 0, 10, 4),
        };
        browseFileButton.Click += OnBrowseFileClicked;

        var actionArgsLabel = new Label
        {
            Text = "Arguments:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };

        actionArgumentsTextBox = new TextBox
        {
            Dock = DockStyle.Fill,
            PlaceholderText = "Optional (e.g. --profile work)",
            AccessibleName = "Custom action arguments",
            TabIndex = 13,
            Margin = new Padding(0, 0, 0, 4),
        };
        actionArgumentsTextBox.TextChanged += OnCustomActionInputChanged;

        addActionButton = new Button
        {
            Text = "Add",
            AccessibleName = "Add custom action",
            AutoSize = true,
            MinimumSize = new Size(70, 26),
            TabIndex = 14,
            Margin = new Padding(0, 0, 6, 0),
        };
        addActionButton.Click += OnAddCustomActionClicked;

        updateActionButton = new Button
        {
            Text = "Update",
            AccessibleName = "Update custom action",
            AutoSize = true,
            MinimumSize = new Size(70, 26),
            TabIndex = 15,
            Enabled = false,
            Margin = new Padding(0, 0, 6, 0),
        };
        updateActionButton.Click += OnUpdateCustomActionClicked;

        removeActionButton = new Button
        {
            Text = "Remove",
            AccessibleName = "Remove custom action",
            AutoSize = true,
            MinimumSize = new Size(74, 26),
            TabIndex = 16,
            Enabled = false,
            Margin = new Padding(0),
        };
        removeActionButton.Click += OnRemoveCustomActionClicked;

        var actionButtonsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 2, 0, 0),
            Padding = new Padding(0),
        };
        actionButtonsFlow.Controls.Add(addActionButton);
        actionButtonsFlow.Controls.Add(updateActionButton);
        actionButtonsFlow.Controls.Add(removeActionButton);

        actionEditorLayout.Controls.Add(actionIdLabel, 0, 0);
        actionEditorLayout.Controls.Add(actionIdTextBox, 1, 0);
        actionEditorLayout.Controls.Add(actionTypeLabel, 2, 0);
        actionEditorLayout.Controls.Add(actionTypeComboBox, 3, 0);
        actionEditorLayout.SetColumnSpan(actionTypeComboBox, 2);

        actionEditorLayout.Controls.Add(actionPathLabel, 0, 1);
        actionEditorLayout.Controls.Add(actionPathTextBox, 1, 1);
        actionEditorLayout.Controls.Add(browseFileButton, 2, 1);
        actionEditorLayout.Controls.Add(actionArgsLabel, 3, 1);
        actionEditorLayout.Controls.Add(actionArgumentsTextBox, 4, 1);

        // Adjust path/args layout cleanly across columns 1..4 on row 1:
        // Move path span & browse cleanly: wait - 5 columns: [Label][TextBox+Browse][Label][TextBox] works cleaner with 4 cols!
        // Let's re-seat row 1 using a nested path+browse panel in col 1 so columns align neatly.
        actionEditorLayout.Controls.Remove(actionPathTextBox);
        actionEditorLayout.Controls.Remove(browseFileButton);
        actionEditorLayout.Controls.Remove(actionArgsLabel);
        actionEditorLayout.Controls.Remove(actionArgumentsTextBox);
        actionEditorLayout.SetColumnSpan(actionTypeComboBox, 1);
        actionEditorLayout.ColumnCount = 4;
        actionEditorLayout.ColumnStyles.Clear();
        actionEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actionEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55F));
        actionEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actionEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45F));

        var pathWithBrowseLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 10, 4),
            Padding = new Padding(0),
        };
        pathWithBrowseLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        pathWithBrowseLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathWithBrowseLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        actionPathTextBox.Margin = new Padding(0, 0, 6, 0);
        browseFileButton.Margin = new Padding(0);
        pathWithBrowseLayout.Controls.Add(actionPathTextBox, 0, 0);
        pathWithBrowseLayout.Controls.Add(browseFileButton, 1, 0);

        actionEditorLayout.Controls.Add(pathWithBrowseLayout, 1, 1);
        actionEditorLayout.Controls.Add(actionArgsLabel, 2, 1);
        actionEditorLayout.Controls.Add(actionArgumentsTextBox, 3, 1);

        actionEditorLayout.Controls.Add(actionButtonsFlow, 0, 2);
        actionEditorLayout.SetColumnSpan(actionButtonsFlow, 4);

        customActionValidationLabel = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = SystemColors.ControlText,
            AccessibleName = "Custom action validation status",
            Margin = new Padding(0, 2, 0, 0),
        };

        actionsLayout.Controls.Add(customActionsListView, 0, 0);
        actionsLayout.Controls.Add(actionEditorLayout, 0, 1);
        actionsLayout.Controls.Add(customActionValidationLabel, 0, 2);

        actionsGroup.Controls.Add(actionsLayout);

        rootLayout.Controls.Add(triggersGroup, 0, 0);
        rootLayout.Controls.Add(actionsGroup, 0, 1);
        Controls.Add(rootLayout);

        RefreshActionSelector(preferredSelection: DefaultSelectedActionId);
        SyncCustomActionTypeUi();
        UpdateTriggerValidationAndConflicts();
        UpdateCustomActionValidation();
        UpdateButtonStates();

        ResumeLayout(performLayout: true);
    }
}
