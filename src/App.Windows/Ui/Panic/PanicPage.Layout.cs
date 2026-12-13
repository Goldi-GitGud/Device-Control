using System.ComponentModel;
using System.Text;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Panic;

public sealed partial class PanicPage
{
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
}
