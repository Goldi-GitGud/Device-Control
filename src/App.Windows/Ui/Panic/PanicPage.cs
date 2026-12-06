using System.ComponentModel;
using System.Text;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Panic;

public sealed class PanicPage : SettingsPageBase
{
    private static readonly CategoryDefinition[] CategoryDefinitions =
    {
        new(
            ConfigPanicCategory.Mic,
            "&Microphone",
            "Microphone",
            "Mutes all active audio capture endpoints in the user session (mic.off)."),
        new(
            ConfigPanicCategory.Camera,
            "&Camera",
            "Camera",
            "Disables camera and USB video imaging devices via the LocalSystem service (camera.off)."),
        new(
            ConfigPanicCategory.Bluetooth,
            "&Bluetooth",
            "Bluetooth",
            "Turns off Bluetooth radios in the user session (bluetooth.off)."),
        new(
            ConfigPanicCategory.Wifi,
            "&WiFi",
            "WiFi",
            "Disables physical WiFi adapters via the LocalSystem service (wifi.off; cuts wireless network connectivity)."),
        new(
            ConfigPanicCategory.Ethernet,
            "&Ethernet",
            "Ethernet",
            "Disables physical Ethernet adapters via the LocalSystem service (ethernet.off; cuts wired network connectivity)."),
    };

    private static readonly ProfileTargetDefinition[] ProfileTargetDefinitions =
    {
        new(ConfigProfileTarget.Mic, "Microphone (mic.off)"),
        new(ConfigProfileTarget.Camera, "Camera (camera.off)"),
        new(ConfigProfileTarget.Bluetooth, "Bluetooth (bluetooth.off)"),
        new(ConfigProfileTarget.Wifi, "WiFi (wifi.off)"),
        new(ConfigProfileTarget.Ethernet, "Ethernet (ethernet.off)"),
        new(ConfigProfileTarget.Screen, "Privacy Curtain (screen.off)"),
        new(ConfigProfileTarget.Obs, "OBS Privacy Scene (obs.privacy.off)"),
        new(ConfigProfileTarget.VirtualCamera, "Virtual Camera (vcam.off)"),
    };

    private readonly ISettingsHostServices services;
    private readonly Dictionary<ConfigPanicCategory, CheckBox> categoryCheckBoxes = new();
    private readonly List<Label> wrappingLabels = new();
    private readonly HashSet<ConfigPanicCategory> loadedCategories = new();
    private readonly List<ConfigProfile> loadedProfiles = new();
    private readonly List<ConfigProfile> profiles = new();
    private readonly HashSet<string> existingActionIds = new(StringComparer.Ordinal);
    private readonly Font headingFont;

    private readonly Label introLabel;
    private readonly Panel connectivityWarningBanner;
    private readonly Label connectivityWarningLabel;
    private readonly Panel emptySelectionBanner;
    private readonly Label emptySelectionLabel;
    private readonly Button resetDefaultsButton;

    private ListView profilesListView = null!;
    private TextBox profileNameTextBox = null!;
    private TextBox profileIdTextBox = null!;
    private CheckedListBox profileTargetsCheckedList = null!;
    private Button addProfileButton = null!;
    private Button updateProfileButton = null!;
    private Button removeProfileButton = null!;
    private Button addMeetingPresetButton = null!;
    private Button runProfileButton = null!;
    private Label profileValidationLabel = null!;

    private CancellationTokenSource? profileRunCts;
    private bool suppressCategoryChangeEvents;
    private bool suppressProfileInputEvents;
    private bool profileIdEditedManually;
    private bool isRunningProfile;

    public PanicPage(ISettingsHostServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;
        AutoScroll = true;
        headingFont = new Font(Font, FontStyle.Bold);

        SuspendLayout();

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            ColumnCount = 1,
            RowCount = 7,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        var titleLabel = new Label
        {
            Text = "Lockdown Membership",
            Font = headingFont,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
            AccessibleName = "Lockdown section heading",
        };
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.Controls.Add(titleLabel, 0, 0);

        introLabel = new Label
        {
            Text = "Select the device families turned off when Lockdown runs. Recorded devices are restored by End Lockdown / Restore All, when the app exits cleanly, or automatically by the LocalSystem service after a crash or reboot.",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10),
            AccessibleName = "Lockdown section description",
        };
        wrappingLabels.Add(introLabel);
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.Controls.Add(introLabel, 0, 1);

        connectivityWarningLabel = new Label
        {
            Text = "Warning: Including WiFi or Ethernet will cut active network connectivity when Lockdown runs. Use End Lockdown / Restore All or exit the app cleanly so the LocalSystem service restores your network adapters.",
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            AccessibleName = "Connectivity warning message",
        };
        connectivityWarningBanner = CreateBannerPanel(
            name: "connectivityWarningBanner",
            accessibleName: "Connectivity warning banner",
            label: connectivityWarningLabel);
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.Controls.Add(connectivityWarningBanner, 0, 2);

        emptySelectionLabel = new Label
        {
            Text = "Note: No device families are selected. This configuration is valid, and Lockdown will have no enabled categories to turn off.",
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            AccessibleName = "Empty lockdown selection message",
        };
        emptySelectionBanner = CreateBannerPanel(
            name: "emptySelectionBanner",
            accessibleName: "Empty lockdown selection note",
            label: emptySelectionLabel);
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.Controls.Add(emptySelectionBanner, 0, 3);

        var familiesGroup = BuildCategoriesGroup();
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.Controls.Add(familiesGroup, 0, 4);

        resetDefaultsButton = new Button
        {
            Name = "resetDefaultsButton",
            Text = "&Reset to Defaults",
            AccessibleName = "Reset to Defaults",
            AutoSize = true,
            MinimumSize = new Size(136, 28),
            TabIndex = CategoryDefinitions.Length,
            Margin = new Padding(0, 8, 0, 0),
        };
        resetDefaultsButton.Click += OnResetDefaultsClicked;

        var actionsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        actionsFlow.Controls.Add(resetDefaultsButton);
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.Controls.Add(actionsFlow, 0, 5);

        var profilesGroup = BuildProfilesGroup();
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.Controls.Add(profilesGroup, 0, 6);

        Controls.Add(rootLayout);
        SizeChanged += OnPageSizeChanged;

        ApplyDefaultsWithoutDirty();
        UpdateProfileButtonStates();
        UpdateProfileValidationLabel(null);
        UpdateWrapWidths();
        ResumeLayout(performLayout: true);
    }

    public override string PageId => "panic";

    public override string Title => "Lockdown";

    public override int SortOrder => 30;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<ConfigPanicCategory> SelectedCategories => GetSelectedCategories();

    public override void LoadFromConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var includes = document.Settings?.Panic?.Includes ?? ConfigPanic.DefaultIncludes;
        ExecuteLoad(() =>
        {
            loadedCategories.Clear();
            foreach (var category in includes)
            {
                if (categoryCheckBoxes.ContainsKey(category))
                {
                    loadedCategories.Add(category);
                }
            }

            SetCheckedCategories(loadedCategories);
            UpdateInlineBanners();

            existingActionIds.Clear();
            foreach (var action in document.Actions)
            {
                if (!string.IsNullOrWhiteSpace(action.Id))
                {
                    existingActionIds.Add(action.Id);
                }
            }

            loadedProfiles.Clear();
            profiles.Clear();
            foreach (var profile in document.GetProfiles())
            {
                var copy = profile with
                {
                    Includes = Array.AsReadOnly((profile.Includes ?? Array.Empty<ConfigProfileTarget>()).ToArray()),
                };
                loadedProfiles.Add(copy);
                profiles.Add(copy);
            }

            RefreshProfilesListView(profiles.Count > 0 ? 0 : -1);
            if (profiles.Count == 0)
            {
                ClearProfileDraftInputs();
            }

            UpdateProfileButtonStates();
            UpdateProfileValidationLabel(null);
        });
    }

    public override IReadOnlyList<ConfigError> ValidatePage()
    {
        var errors = new List<ConfigError>();
        var seenIds = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var i = 0; i < profiles.Count; i++)
        {
            var profile = profiles[i];
            var basePath = $"$.profiles[{i}]";
            var idPath = $"{basePath}.id";
            if (ConfigValidationRules.ValidateActionId(profile.Id, idPath, errors))
            {
                if (!ConfigActionCatalog.IsProfileActionId(profile.Id))
                {
                    errors.Add(new ConfigError(
                        idPath,
                        $"profile id '{profile.Id}' must start with '{ConfigActionCatalog.ProfileActionPrefix}'"));
                }
                else if (ConfigActionCatalog.IsBuiltIn(profile.Id))
                {
                    errors.Add(new ConfigError(idPath, $"'{profile.Id}' is reserved for a built-in action"));
                }
                else if (seenIds.TryGetValue(profile.Id, out var first))
                {
                    errors.Add(new ConfigError(
                        idPath,
                        $"duplicate profile id '{profile.Id}' (first declared at $.profiles[{first}].id)"));
                }
                else if (existingActionIds.Contains(profile.Id))
                {
                    errors.Add(new ConfigError(
                        idPath,
                        $"profile id '{profile.Id}' conflicts with an existing action id"));
                }
                else
                {
                    seenIds.Add(profile.Id, i);
                }
            }

            var namePath = $"{basePath}.name";
            if (string.IsNullOrWhiteSpace(profile.Name))
            {
                errors.Add(new ConfigError(namePath, "must not be empty"));
            }
            else if (profile.Name.Length > ConfigActionCatalog.MaxProfileNameLength)
            {
                errors.Add(new ConfigError(
                    namePath,
                    $"must be at most {ConfigActionCatalog.MaxProfileNameLength} characters"));
            }
            else if (profile.Name.Any(char.IsControl))
            {
                errors.Add(new ConfigError(namePath, "must not contain control characters"));
            }

            if (profile.Includes.Count == 0)
            {
                errors.Add(new ConfigError($"{basePath}.includes", "must include at least one target"));
            }
        }

        return errors;
    }

    public override ConfigDocument ApplyToConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var settings = document.Settings ?? new ConfigSettings();
        var panic = settings.Panic ?? new ConfigPanic();

        return document with
        {
            Settings = settings with
            {
                Panic = panic with
                {
                    Includes = Array.AsReadOnly(GetSelectedCategories()),
                },
            },
            Profiles = profiles.Count == 0
                ? null
                : Array.AsReadOnly(profiles.Select(static p => p with
                {
                    Includes = Array.AsReadOnly(p.Includes.ToArray()),
                }).ToArray()),
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            profileRunCts?.Cancel();
            profileRunCts?.Dispose();
            profileRunCts = null;

            SizeChanged -= OnPageSizeChanged;
            resetDefaultsButton.Click -= OnResetDefaultsClicked;

            foreach (var checkBox in categoryCheckBoxes.Values)
            {
                checkBox.CheckedChanged -= OnCategoryCheckedChanged;
            }

            profilesListView.SelectedIndexChanged -= OnProfileSelectionChanged;
            profileNameTextBox.TextChanged -= OnProfileNameChanged;
            profileIdTextBox.TextChanged -= OnProfileIdChanged;
            profileTargetsCheckedList.ItemCheck -= OnProfileTargetItemCheck;
            addProfileButton.Click -= OnAddProfileClicked;
            updateProfileButton.Click -= OnUpdateProfileClicked;
            removeProfileButton.Click -= OnRemoveProfileClicked;
            addMeetingPresetButton.Click -= OnAddMeetingPresetClicked;
            runProfileButton.Click -= OnRunProfileClicked;

            headingFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private GroupBox BuildCategoriesGroup()
    {
        var group = new GroupBox
        {
            Text = "Included device families",
            AccessibleName = "Included device families",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0),
            Padding = new Padding(12, 8, 12, 10),
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            ColumnCount = 1,
            RowCount = CategoryDefinitions.Length * 2,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        var row = 0;
        for (var i = 0; i < CategoryDefinitions.Length; i++)
        {
            var definition = CategoryDefinitions[i];

            var checkBox = new CheckBox
            {
                Name = $"panicCategoryCheckBox_{definition.Category}",
                Text = definition.Text,
                AccessibleName = definition.AccessibleName,
                AccessibleDescription = definition.Description,
                AutoSize = true,
                TabIndex = i,
                Margin = new Padding(0, i == 0 ? 2 : 6, 0, 2),
            };
            checkBox.CheckedChanged += OnCategoryCheckedChanged;
            categoryCheckBoxes.Add(definition.Category, checkBox);

            var descriptionLabel = new Label
            {
                Text = definition.Description,
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(22, 0, 0, 4),
                AccessibleName = $"{definition.AccessibleName} description",
            };
            wrappingLabels.Add(descriptionLabel);

            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(checkBox, 0, row++);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(descriptionLabel, 0, row++);
        }

        group.Controls.Add(layout);
        return group;
    }

    private GroupBox BuildProfilesGroup()
    {
        var group = new GroupBox
        {
            Name = "profilesGroup",
            Text = "Named Profiles (e.g. Meeting Privacy)",
            AccessibleName = "Named Profiles",
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 14, 0, 0),
            Padding = new Padding(12, 8, 12, 10),
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            ColumnCount = 1,
            RowCount = 5,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        for (var i = 0; i < 5; i++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        var profileIntro = new Label
        {
            Text = "Create reusable presets that turn off chosen targets together. Profiles appear in the Tray Profiles menu and Shortcuts action dropdown after saving.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 0, 0, 6),
        };
        wrappingLabels.Add(profileIntro);

        profilesListView = new ListView
        {
            Name = "profilesListView",
            AccessibleName = "Named profiles list",
            Dock = DockStyle.Top,
            View = System.Windows.Forms.View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Height = 92,
            Margin = new Padding(0, 0, 0, 6),
            TabIndex = 10,
        };
        profilesListView.Columns.Add("Name", 145);
        profilesListView.Columns.Add("Action ID", 155);
        profilesListView.Columns.Add("Targets", 220);
        profilesListView.SelectedIndexChanged += OnProfileSelectionChanged;

        var editorGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            ColumnCount = 4,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 6),
            Padding = new Padding(0),
        };
        editorGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        editorGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        editorGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        editorGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
        editorGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        editorGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var nameLabel = new Label
        {
            Text = "Name:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };
        profileNameTextBox = new TextBox
        {
            Name = "profileNameTextBox",
            AccessibleName = "Profile name",
            Dock = DockStyle.Fill,
            MaxLength = ConfigActionCatalog.MaxProfileNameLength,
            PlaceholderText = "e.g. Meeting Privacy",
            Margin = new Padding(0, 2, 10, 4),
            TabIndex = 11,
        };
        profileNameTextBox.TextChanged += OnProfileNameChanged;

        var idLabel = new Label
        {
            Text = "Action ID:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };
        profileIdTextBox = new TextBox
        {
            Name = "profileIdTextBox",
            AccessibleName = "Profile action id",
            Dock = DockStyle.Fill,
            MaxLength = ConfigActionCatalog.MaxActionIdLength,
            PlaceholderText = "profile.meeting",
            Margin = new Padding(0, 2, 0, 4),
            TabIndex = 12,
        };
        profileIdTextBox.TextChanged += OnProfileIdChanged;

        var targetsLabel = new Label
        {
            Text = "Targets:",
            AutoSize = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };
        profileTargetsCheckedList = new CheckedListBox
        {
            Name = "profileTargetsCheckedList",
            AccessibleName = "Profile targets",
            Dock = DockStyle.Fill,
            CheckOnClick = true,
            IntegralHeight = false,
            Height = 84,
            Margin = new Padding(0, 2, 0, 2),
            TabIndex = 13,
        };
        foreach (var targetDef in ProfileTargetDefinitions)
        {
            profileTargetsCheckedList.Items.Add(targetDef.Label, false);
        }

        profileTargetsCheckedList.ItemCheck += OnProfileTargetItemCheck;

        editorGrid.Controls.Add(nameLabel, 0, 0);
        editorGrid.Controls.Add(profileNameTextBox, 1, 0);
        editorGrid.Controls.Add(idLabel, 2, 0);
        editorGrid.Controls.Add(profileIdTextBox, 3, 0);
        editorGrid.Controls.Add(targetsLabel, 0, 1);
        editorGrid.Controls.Add(profileTargetsCheckedList, 1, 1);
        editorGrid.SetColumnSpan(profileTargetsCheckedList, 3);

        var profileButtonsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 4),
            Padding = new Padding(0),
        };

        addProfileButton = new Button
        {
            Name = "addProfileButton",
            Text = "Add Profile",
            AccessibleName = "Add profile",
            AutoSize = true,
            MinimumSize = new Size(86, 26),
            Margin = new Padding(0, 0, 6, 2),
            TabIndex = 14,
        };
        addProfileButton.Click += OnAddProfileClicked;

        updateProfileButton = new Button
        {
            Name = "updateProfileButton",
            Text = "Update",
            AccessibleName = "Update profile",
            AutoSize = true,
            MinimumSize = new Size(72, 26),
            Margin = new Padding(0, 0, 6, 2),
            TabIndex = 15,
        };
        updateProfileButton.Click += OnUpdateProfileClicked;

        removeProfileButton = new Button
        {
            Name = "removeProfileButton",
            Text = "Remove",
            AccessibleName = "Remove profile",
            AutoSize = true,
            MinimumSize = new Size(74, 26),
            Margin = new Padding(0, 0, 6, 2),
            TabIndex = 16,
        };
        removeProfileButton.Click += OnRemoveProfileClicked;

        addMeetingPresetButton = new Button
        {
            Name = "addMeetingPresetButton",
            Text = "Add \"Meeting Privacy\"",
            AccessibleName = "Add Meeting Privacy preset",
            AutoSize = true,
            MinimumSize = new Size(138, 26),
            Margin = new Padding(0, 0, 6, 2),
            TabIndex = 17,
        };
        addMeetingPresetButton.Click += OnAddMeetingPresetClicked;

        runProfileButton = new Button
        {
            Name = "runProfileButton",
            Text = "Run Profile",
            AccessibleName = "Run selected profile",
            AutoSize = true,
            MinimumSize = new Size(88, 26),
            Margin = new Padding(0, 0, 0, 2),
            TabIndex = 18,
        };
        runProfileButton.Click += OnRunProfileClicked;

        profileButtonsFlow.Controls.Add(addProfileButton);
        profileButtonsFlow.Controls.Add(updateProfileButton);
        profileButtonsFlow.Controls.Add(removeProfileButton);
        profileButtonsFlow.Controls.Add(addMeetingPresetButton);
        profileButtonsFlow.Controls.Add(runProfileButton);

        profileValidationLabel = new Label
        {
            Name = "profileValidationLabel",
            AccessibleName = "Profile validation status",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0),
        };
        wrappingLabels.Add(profileValidationLabel);

        layout.Controls.Add(profileIntro, 0, 0);
        layout.Controls.Add(profilesListView, 0, 1);
        layout.Controls.Add(editorGrid, 0, 2);
        layout.Controls.Add(profileButtonsFlow, 0, 3);
        layout.Controls.Add(profileValidationLabel, 0, 4);

        group.Controls.Add(layout);
        return group;
    }

    private static Panel CreateBannerPanel(string name, string accessibleName, Label label)
    {
        var panel = new Panel
        {
            Name = name,
            AccessibleName = accessibleName,
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            Margin = new Padding(0, 0, 0, 10),
            Padding = new Padding(10, 8, 10, 8),
            Visible = false,
        };
        panel.Controls.Add(label);
        return panel;
    }

    private void ApplyDefaultsWithoutDirty()
    {
        ExecuteLoad(() =>
        {
            loadedCategories.Clear();
            foreach (var category in ConfigPanic.DefaultIncludes)
            {
                if (categoryCheckBoxes.ContainsKey(category))
                {
                    loadedCategories.Add(category);
                }
            }

            SetCheckedCategories(loadedCategories);
            UpdateInlineBanners();
        });
    }

    private void SetCheckedCategories(IEnumerable<ConfigPanicCategory> categories)
    {
        var target = new HashSet<ConfigPanicCategory>(categories);
        foreach (var (category, checkBox) in categoryCheckBoxes)
        {
            checkBox.Checked = target.Contains(category);
        }
    }

    private ConfigPanicCategory[] GetSelectedCategories()
    {
        var selected = new List<ConfigPanicCategory>(CategoryDefinitions.Length);
        foreach (var definition in CategoryDefinitions)
        {
            if (categoryCheckBoxes.TryGetValue(definition.Category, out var checkBox) && checkBox.Checked)
            {
                selected.Add(definition.Category);
            }
        }

        return selected.ToArray();
    }

    private void OnCategoryCheckedChanged(object? sender, EventArgs e)
    {
        if (IsLoading || suppressCategoryChangeEvents)
        {
            return;
        }

        UpdateInlineBanners();
        UpdateDirtyState();
    }

    private void OnResetDefaultsClicked(object? sender, EventArgs e)
    {
        suppressCategoryChangeEvents = true;
        try
        {
            SetCheckedCategories(ConfigPanic.DefaultIncludes);
        }
        finally
        {
            suppressCategoryChangeEvents = false;
        }

        UpdateInlineBanners();
        UpdateDirtyState();
    }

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
                ConfigProfileTarget.Obs,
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

    private void OnPageSizeChanged(object? sender, EventArgs e) => UpdateWrapWidths();

    private void UpdateInlineBanners()
    {
        var wifiChecked = categoryCheckBoxes[ConfigPanicCategory.Wifi].Checked;
        var ethernetChecked = categoryCheckBoxes[ConfigPanicCategory.Ethernet].Checked;
        connectivityWarningBanner.Visible = wifiChecked || ethernetChecked;

        var anyChecked = false;
        foreach (var checkBox in categoryCheckBoxes.Values)
        {
            if (checkBox.Checked)
            {
                anyChecked = true;
                break;
            }
        }

        emptySelectionBanner.Visible = !anyChecked;
    }

    private void UpdateDirtyState()
    {
        var dirty = ProfilesDifferFromLoaded();
        if (!dirty)
        {
            foreach (var (category, checkBox) in categoryCheckBoxes)
            {
                if (checkBox.Checked != loadedCategories.Contains(category))
                {
                    dirty = true;
                    break;
                }
            }
        }

        SetDirty(dirty);
    }

    private bool ProfilesDifferFromLoaded()
    {
        if (profiles.Count != loadedProfiles.Count)
        {
            return true;
        }

        for (var i = 0; i < profiles.Count; i++)
        {
            var a = profiles[i];
            var b = loadedProfiles[i];
            if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal)
                || !string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                || !a.Includes.SequenceEqual(b.Includes))
            {
                return true;
            }
        }

        return false;
    }

    private void UpdateWrapWidths()
    {
        var clientWidth = ClientSize.Width > 0 ? ClientSize.Width : 520;
        var baseWidth = Math.Max(220, clientWidth - Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 8);

        foreach (var label in wrappingLabels)
        {
            var indent = label.Margin.Left > 0 ? label.Margin.Left + 28 : 0;
            label.MaximumSize = new Size(Math.Max(160, baseWidth - indent), 0);
        }

        var bannerLabelWidth = Math.Max(160, baseWidth - 24);
        connectivityWarningLabel.MaximumSize = new Size(bannerLabelWidth, 0);
        emptySelectionLabel.MaximumSize = new Size(bannerLabelWidth, 0);
    }

    private sealed record CategoryDefinition(
        ConfigPanicCategory Category,
        string Text,
        string AccessibleName,
        string Description);

    private sealed record ProfileTargetDefinition(
        ConfigProfileTarget Target,
        string Label);
}
