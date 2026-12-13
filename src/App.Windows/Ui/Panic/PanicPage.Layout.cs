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
        var group = new SectionGroupBox
        {
            Text = "Included device families",
            AccessibleName = "Included device families",
            Margin = new Padding(0),
            Padding = new Padding(12, 8, 12, 10),
        };
        group.SuspendLayout();

        var layout = new StackPanel
        {
            Spacing = 2,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        layout.SuspendLayout();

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

            var descriptionLabel = UiFactory.Label(
                definition.Description,
                foreColor: SystemColors.GrayText,
                margin: new Padding(22, 0, 0, 4),
                accessibleName: $"{definition.AccessibleName} description");

            layout.Controls.Add(checkBox);
            layout.Controls.Add(descriptionLabel);
        }

        group.Controls.Add(layout);
        return group;
    }

    private GroupBox BuildProfilesGroup()
    {
        var group = new SectionGroupBox
        {
            Name = "profilesGroup",
            Text = "Named Profiles (e.g. Meeting Privacy)",
            AccessibleName = "Named Profiles",
            Margin = new Padding(0, 4, 0, 0),
            Padding = new Padding(12, 8, 12, 10),
        };
        group.SuspendLayout();

        var layout = new StackPanel
        {
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        layout.SuspendLayout();

        var profileIntro = UiFactory.Label(
            "Create reusable presets that turn off chosen targets together. Profiles appear in the Tray Profiles menu and Shortcuts action dropdown after saving.",
            foreColor: SystemColors.GrayText);

        profilesListView = new ListView
        {
            Name = "profilesListView",
            AccessibleName = "Named profiles list",
            View = System.Windows.Forms.View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Height = 104,
            Margin = new Padding(0),
            TabIndex = 10,
        };
        UiFactory.EnableDoubleBuffering(profilesListView);
        profilesListView.Columns.Add("Name", 145);
        profilesListView.Columns.Add("Action ID", 155);
        profilesListView.Columns.Add("Targets", 220);
        profilesListView.SelectedIndexChanged += OnProfileSelectionChanged;

        var fieldsRow = new RowPanel
        {
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        fieldsRow.SuspendLayout();

        var nameLabel = UiFactory.Label("Name:", margin: Padding.Empty);
        profileNameTextBox = new TextBox
        {
            Name = "profileNameTextBox",
            AccessibleName = "Profile name",
            MaxLength = ConfigActionCatalog.MaxProfileNameLength,
            PlaceholderText = "e.g. Meeting Privacy",
            Margin = new Padding(0, 0, 6, 0),
            TabIndex = 11,
        };
        profileNameTextBox.TextChanged += OnProfileNameChanged;

        var idLabel = UiFactory.Label("Action ID:", margin: Padding.Empty);
        profileIdTextBox = new TextBox
        {
            Name = "profileIdTextBox",
            AccessibleName = "Profile action id",
            MaxLength = ConfigActionCatalog.MaxActionIdLength,
            PlaceholderText = "profile.meeting",
            Margin = Padding.Empty,
            TabIndex = 12,
        };
        profileIdTextBox.TextChanged += OnProfileIdChanged;

        fieldsRow.Controls.Add(nameLabel);
        fieldsRow.Controls.Add(profileNameTextBox);
        fieldsRow.Controls.Add(idLabel);
        fieldsRow.Controls.Add(profileIdTextBox);
        fieldsRow.SetFillWeight(profileNameTextBox, 0.5f);
        fieldsRow.SetFillWeight(profileIdTextBox, 0.5f);

        var targetsRow = new RowPanel
        {
            Spacing = 8,
            VerticalCenter = false,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        targetsRow.SuspendLayout();

        var targetsLabel = UiFactory.Label(
            "Targets:",
            margin: new Padding(0, 4, 0, 0));
        profileTargetsCheckedList = new CheckedListBox
        {
            Name = "profileTargetsCheckedList",
            AccessibleName = "Profile targets",
            CheckOnClick = true,
            IntegralHeight = false,
            Height = 96,
            Margin = Padding.Empty,
            TabIndex = 13,
        };
        foreach (var targetDef in ProfileTargetDefinitions)
        {
            profileTargetsCheckedList.Items.Add(targetDef.Label, false);
        }

        profileTargetsCheckedList.ItemCheck += OnProfileTargetItemCheck;

        targetsRow.Controls.Add(targetsLabel);
        targetsRow.Controls.Add(profileTargetsCheckedList);
        targetsRow.SetFillWeight(profileTargetsCheckedList, 1f);

        var profileButtonsRow = new RowPanel
        {
            Wrap = true,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        profileButtonsRow.SuspendLayout();

        addProfileButton = UiFactory.Button("Add Profile", "Add profile", OnAddProfileClicked, new Size(86, 26), Padding.Empty, tabIndex: 14, name: "addProfileButton");
        updateProfileButton = UiFactory.Button("Update", "Update profile", OnUpdateProfileClicked, new Size(72, 26), Padding.Empty, tabIndex: 15, name: "updateProfileButton");
        removeProfileButton = UiFactory.Button("Remove", "Remove profile", OnRemoveProfileClicked, new Size(74, 26), Padding.Empty, tabIndex: 16, name: "removeProfileButton");
        addMeetingPresetButton = UiFactory.Button("Add \"Meeting Privacy\"", "Add Meeting Privacy preset", OnAddMeetingPresetClicked, new Size(138, 26), Padding.Empty, tabIndex: 17, name: "addMeetingPresetButton");
        runProfileButton = UiFactory.Button("Run Profile", "Run selected profile", OnRunProfileClicked, new Size(88, 26), Padding.Empty, tabIndex: 18, name: "runProfileButton");

        profileButtonsRow.Controls.Add(addProfileButton);
        profileButtonsRow.Controls.Add(updateProfileButton);
        profileButtonsRow.Controls.Add(removeProfileButton);
        profileButtonsRow.Controls.Add(addMeetingPresetButton);
        profileButtonsRow.Controls.Add(runProfileButton);

        profileValidationLabel = UiFactory.Label(
            string.Empty,
            foreColor: SystemColors.GrayText,
            accessibleName: "Profile validation status");
        profileValidationLabel.Name = "profileValidationLabel";

        layout.Controls.Add(profileIntro);
        layout.Controls.Add(profilesListView);
        layout.Controls.Add(fieldsRow);
        layout.Controls.Add(targetsRow);
        layout.Controls.Add(profileButtonsRow);
        layout.Controls.Add(profileValidationLabel);

        group.Controls.Add(layout);
        return group;
    }

    private static Panel CreateBannerPanel(
        string name,
        string accessibleName,
        string text,
        string labelAccessibleName)
    {
        var panel = UiFactory.NoticeBanner(
            text,
            accessibleName,
            labelAccessibleName,
            out _,
            margin: new Padding(0),
            visible: false);
        panel.Name = name;
        return panel;
    }
}
