using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

/// <summary>
/// Settings page for configuring hotkey triggers and user-defined Launch / Audio actions.
/// </summary>
public sealed class ShortcutsPage : SettingsPageBase
{
    private readonly ISettingsHostServices services;
    private readonly Func<string?, string?> browseFile;

    private readonly List<ConfigAction> preservedNonCustomActions = new();
    private readonly List<ShortcutsValidation.CustomActionDraft> customActions = new();
    private readonly List<ConfigTrigger> triggers = new();

    private readonly ListView triggersListView;
    private readonly HotkeyCaptureBox hotkeyCaptureBox;
    private readonly ComboBox triggerActionComboBox;
    private readonly Button addTriggerButton;
    private readonly Button updateTriggerButton;
    private readonly Button removeTriggerButton;
    private readonly Button clearTriggerButton;
    private readonly Button previewActionButton;
    private readonly Label triggerValidationLabel;
    private readonly Label conflictWarningLabel;
    private readonly Label previewResultLabel;
    private readonly ToolTip toolTip;

    private readonly ListView customActionsListView;
    private readonly TextBox actionIdTextBox;
    private readonly ComboBox actionTypeComboBox;
    private readonly Label actionPathLabel;
    private readonly TextBox actionPathTextBox;
    private readonly Button browseFileButton;
    private readonly TextBox actionArgumentsTextBox;
    private readonly Button addActionButton;
    private readonly Button updateActionButton;
    private readonly Button removeActionButton;
    private readonly Label customActionValidationLabel;

    private CancellationTokenSource? previewCts;
    private bool isPreviewRunning;
    private bool synchronizingSelection;
    private bool hasDraftExternalConflict;
    private string? lastConflictQueryKey;
    private ConflictCheckSnapshot? lastConflictSnapshot;

    /// <summary>
    /// Initializes the shortcuts settings page.
    /// </summary>
    /// <param name="services">Host services for conflict checking and action testing.</param>
    /// <param name="browseFile">
    /// Optional file-picker delegate invoked when the user clicks <c>Browse...</c>.
    /// Defaults to a WinForms <see cref="OpenFileDialog"/> opened only on user click.
    /// </param>
    public ShortcutsPage(ISettingsHostServices services, Func<string?, string?>? browseFile = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;
        this.browseFile = browseFile ?? BrowseWithOpenFileDialog;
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
        triggersListView.Columns.Add("Hotkey", 160);
        triggersListView.Columns.Add("Action", 180);
        triggersListView.Columns.Add("Status", 200);
        triggersListView.SelectedIndexChanged += OnTriggerSelectionChanged;

        var triggerEditorLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            RowCount = 2,
            Margin = new Padding(0, 6, 0, 4),
            Padding = new Padding(0),
        };
        triggerEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        triggerEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55F));
        triggerEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        triggerEditorLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45F));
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
            AccessibleName = "Trigger action",
            TabIndex = 2,
            Margin = new Padding(0, 0, 0, 4),
        };
        triggerActionComboBox.SelectedIndexChanged += OnTriggerActionSelectionChanged;

        addTriggerButton = new Button
        {
            Text = "Add",
            AccessibleName = "Add trigger",
            AutoSize = true,
            MinimumSize = new Size(70, 26),
            TabIndex = 3,
            Margin = new Padding(0, 0, 6, 0),
        };
        addTriggerButton.Click += OnAddTriggerClicked;

        updateTriggerButton = new Button
        {
            Text = "Update",
            AccessibleName = "Update trigger",
            AutoSize = true,
            MinimumSize = new Size(70, 26),
            TabIndex = 4,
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
            TabIndex = 5,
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
            TabIndex = 6,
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
            TabIndex = 7,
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
        triggerEditorLayout.Controls.Add(triggerButtonsFlow, 0, 1);
        triggerEditorLayout.SetColumnSpan(triggerButtonsFlow, 4);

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
        customActionsListView.Columns.Add("ID", 150);
        customActionsListView.Columns.Add("Type", 80);
        customActionsListView.Columns.Add("Target", 310);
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

        RefreshActionSelector(preferredSelection: ConfigActionCatalog.BuiltInActionIds[0]);
        SyncCustomActionTypeUi();
        UpdateTriggerValidationAndConflicts();
        UpdateCustomActionValidation();
        UpdateButtonStates();

        ResumeLayout(performLayout: true);
    }

    /// <inheritdoc />
    public override string PageId => "shortcuts";

    /// <inheritdoc />
    public override string Title => "Shortcuts";

    /// <inheritdoc />
    public override int SortOrder => 20;

    /// <inheritdoc />
    public override void LoadFromConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        ExecuteLoad(() =>
        {
            hotkeyCaptureBox.SetRecording(false);

            preservedNonCustomActions.Clear();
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

            triggers.Clear();
            foreach (var trigger in document.Triggers)
            {
                triggers.Add(trigger);
            }

            RefreshCustomActionsListView(selectIndex: customActions.Count > 0 ? 0 : -1);
            RefreshActionSelector(preferredSelection: triggers.Count > 0
                ? triggers[0].Action
                : ConfigActionCatalog.BuiltInActionIds[0]);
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

    /// <inheritdoc />
    public override IReadOnlyList<ConfigError> ValidatePage()
    {
        InvalidateConflictCache();
        var baseErrors = ShortcutsValidation.ValidateAll(customActions, preservedNonCustomActions, triggers);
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

    /// <inheritdoc />
    public override ConfigDocument ApplyToConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var mergedActions = new List<ConfigAction>(document.Actions.Count + customActions.Count);
        foreach (var existing in document.Actions)
        {
            if (existing.Type is not ConfigActionType.Launch and not ConfigActionType.Audio)
            {
                // Preserve Device and Panic actions untouched (including Device = "auto").
                mergedActions.Add(existing);
            }
        }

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

    /// <inheritdoc />
    public override void OnNavigatedTo()
    {
        base.OnNavigatedTo();
        InvalidateConflictCache();
        UpdateTriggerValidationAndConflicts();
        UpdateButtonStates();
    }

    /// <inheritdoc />
    public override void OnNavigatedFrom()
    {
        base.OnNavigatedFrom();
        hotkeyCaptureBox.SetRecording(false);
    }

    /// <summary>
    /// Selects the trigger row at <paramref name="index"/> (or clears selection when negative)
    /// and synchronizes the trigger editor fields.
    /// </summary>
    public void SelectTrigger(int index)
    {
        SelectListViewRow(triggersListView, index);
        if (!triggersListView.IsHandleCreated)
        {
            OnTriggerSelectionChanged(triggersListView, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Selects the custom action row at <paramref name="index"/> (or clears selection when negative)
    /// and synchronizes the custom action editor fields.
    /// </summary>
    public void SelectCustomAction(int index)
    {
        SelectListViewRow(customActionsListView, index);
        if (!customActionsListView.IsHandleCreated)
        {
            OnCustomActionSelectionChanged(customActionsListView, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Executes the currently selected trigger's (or selector's) action through
    /// <see cref="ISettingsHostServices.RunActionAsync"/> with the <c>"ui-test"</c> trigger.
    /// </summary>
    public async Task PreviewSelectedActionAsync()
    {
        if (isPreviewRunning || IsDisposed)
        {
            return;
        }

        var actionId = GetSelectedActionIdForPreview();
        if (string.IsNullOrWhiteSpace(actionId))
        {
            await SetPreviewResultTextAsync("Select a trigger or action to test.").ConfigureAwait(true);
            return;
        }

        isPreviewRunning = true;
        previewActionButton.Enabled = false;
        UiThemeApplier.UpdateSemanticForeColor(previewResultLabel, SystemColors.GrayText);
        previewResultLabel.Text = $"Testing '{actionId}'...";

        previewCts?.Cancel();
        previewCts?.Dispose();
        previewCts = new CancellationTokenSource();
        var token = previewCts.Token;

        try
        {
            var result = await services.RunActionAsync(actionId, "ui-test", token).ConfigureAwait(true);
            await SetPreviewResultTextAsync(FormatActionResult(result), isError: result.Status == ActionStatus.Failed)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            await SetPreviewResultTextAsync("Action test cancelled.", isError: false).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await SetPreviewResultTextAsync($"Action test failed: {ex.Message}", isError: true).ConfigureAwait(true);
        }
        finally
        {
            isPreviewRunning = false;
            await RestorePreviewButtonStateAsync().ConfigureAwait(true);
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            previewCts?.Cancel();
            previewCts?.Dispose();
            previewCts = null;

            triggersListView.SelectedIndexChanged -= OnTriggerSelectionChanged;
            hotkeyCaptureBox.HotkeyTextChanged -= OnTriggerInputChanged;
            hotkeyCaptureBox.RecordingChanged -= OnTriggerInputChanged;
            hotkeyCaptureBox.CaptureErrorChanged -= OnTriggerInputChanged;
            triggerActionComboBox.SelectedIndexChanged -= OnTriggerActionSelectionChanged;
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

    private async void OnPreviewActionClicked(object? sender, EventArgs e)
    {
        try
        {
            await PreviewSelectedActionAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await SetPreviewResultTextAsync($"Action test failed: {ex.Message}", isError: true).ConfigureAwait(true);
        }
    }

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

    private void RefreshTriggersListView(int selectIndex)
    {
        synchronizingSelection = true;
        triggersListView.BeginUpdate();
        try
        {
            triggersListView.Items.Clear();
            var knownIds = BuildKnownActionIdSet();
            var seenCanonicals = new HashSet<string>(StringComparer.Ordinal);

            foreach (var trigger in triggers)
            {
                var status = DescribeTriggerRowStatus(trigger, knownIds, seenCanonicals);
                var item = new ListViewItem(new[]
                {
                    trigger.Hotkey,
                    trigger.Action,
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

    private void RefreshActionSelector(string? preferredSelection)
    {
        var previous = preferredSelection ?? (triggerActionComboBox.SelectedItem as string);
        var items = new List<string>(ConfigActionCatalog.BuiltInActionIds.Count + customActions.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var builtIn in ConfigActionCatalog.BuiltInActionIds)
        {
            if (seen.Add(builtIn))
            {
                items.Add(builtIn);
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

    private void UpdateTriggerValidationAndConflicts()
    {
        var inputMessage = BuildTriggerInputValidationMessage();
        var listErrors = ValidateTriggersOnlySummary();

        if (!string.IsNullOrEmpty(inputMessage))
        {
            UiThemeApplier.UpdateSemanticForeColor(triggerValidationLabel, SystemColors.ControlText);
            triggerValidationLabel.Text = inputMessage;
        }
        else if (!string.IsNullOrEmpty(listErrors))
        {
            UiThemeApplier.UpdateSemanticForeColor(triggerValidationLabel, SystemColors.ControlText);
            triggerValidationLabel.Text = listErrors;
        }
        else
        {
            UiThemeApplier.UpdateSemanticForeColor(triggerValidationLabel, SystemColors.GrayText);
            triggerValidationLabel.Text = "Trigger input is valid.";
        }

        UpdateConflictWarnings();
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
            return $"Duplicate hotkey '{combo.Display}' (already bound to '{triggers[duplicateIndex].Action}').";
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
        var errors = ShortcutsValidation.ValidateAll(customActions, preservedNonCustomActions, triggers);
        foreach (var error in errors)
        {
            if (error.Path.StartsWith("$.triggers", StringComparison.Ordinal))
            {
                return error.ToString();
            }
        }

        return null;
    }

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

        UiThemeApplier.UpdateSemanticForeColor(conflictWarningLabel, SystemColors.ControlText);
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
                UiThemeApplier.UpdateSemanticForeColor(customActionValidationLabel, SystemColors.ControlText);
                customActionValidationLabel.Text = draftErrors[0].Message;
                return;
            }
        }

        if (listActionError is not null)
        {
            UiThemeApplier.UpdateSemanticForeColor(customActionValidationLabel, SystemColors.ControlText);
            customActionValidationLabel.Text = listActionError.ToString();
            return;
        }

        UiThemeApplier.UpdateSemanticForeColor(customActionValidationLabel, SystemColors.GrayText);
        customActionValidationLabel.Text = customActions.Count == 0
            ? "Add optional Launch or Audio custom actions."
            : "Custom actions are valid.";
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

    private string? GetSelectedActionIdForPreview()
    {
        if (triggerActionComboBox.SelectedItem is string selected && !string.IsNullOrWhiteSpace(selected))
        {
            return selected;
        }

        var index = SelectedTriggerIndex;
        if (index >= 0 && index < triggers.Count && !string.IsNullOrWhiteSpace(triggers[index].Action))
        {
            return triggers[index].Action;
        }

        return null;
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

        return reserved;
    }

    private static string DescribeTriggerRowStatus(
        ConfigTrigger trigger,
        HashSet<string> knownIds,
        HashSet<string> seenCanonicals)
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

        return "Valid";
    }

    private static string FormatLaunchTarget(ConfigAction action)
    {
        var exe = action.Executable ?? string.Empty;
        var args = LaunchArgumentsCodec.Format(action.Arguments);
        return string.IsNullOrEmpty(args) ? exe : $"{exe} {args}";
    }

    private static string FormatActionResult(ActionResult result)
    {
        var parts = new List<string>
        {
            $"{result.ActionId}: {result.Status} ({result.Mechanism})",
        };

        if (!string.IsNullOrWhiteSpace(result.VerifiedState))
        {
            parts.Add($"state={result.VerifiedState}");
        }

        if (!string.IsNullOrWhiteSpace(result.Message))
        {
            parts.Add(result.Message);
        }

        if (!string.IsNullOrWhiteSpace(result.Detail))
        {
            parts.Add(result.Detail);
        }

        if (result.Failure is { } failure)
        {
            parts.Add($"failure={failure}");
        }

        return string.Join(" — ", parts);
    }

    private async Task SetPreviewResultTextAsync(string text, bool isError = false)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired && IsHandleCreated)
        {
            await InvokeAsync(() =>
            {
                if (!IsDisposed && !Disposing)
                {
                    UiThemeApplier.UpdateSemanticForeColor(
                        previewResultLabel,
                        isError ? SystemColors.ControlText : SystemColors.GrayText);
                    previewResultLabel.Text = text;
                }
            }).ConfigureAwait(true);
            return;
        }

        UiThemeApplier.UpdateSemanticForeColor(
            previewResultLabel,
            isError ? SystemColors.ControlText : SystemColors.GrayText);
        previewResultLabel.Text = text;
    }

    private async Task RestorePreviewButtonStateAsync()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired && IsHandleCreated)
        {
            await InvokeAsync(() =>
            {
                if (!IsDisposed && !Disposing)
                {
                    UpdateButtonStates();
                }
            }).ConfigureAwait(true);
            return;
        }

        UpdateButtonStates();
    }

    internal static string GetBrowseFileFilter(bool isLaunch) =>
        isLaunch
            ? "Programs and PowerShell Scripts (*.exe;*.ps1)|*.exe;*.ps1|Executables (*.exe)|*.exe|PowerShell Scripts (*.ps1)|*.ps1|All files (*.*)|*.*"
            : "Audio files (*.wav;*.mp3;*.wma;*.ogg)|*.wav;*.mp3;*.wma;*.ogg|All files (*.*)|*.*";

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
