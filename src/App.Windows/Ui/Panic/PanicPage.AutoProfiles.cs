using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Panic;

public sealed partial class PanicPage
{
    private readonly List<ConfigAutoProfileRule> loadedAutoProfileRules = new();
    private readonly List<ConfigAutoProfileRule> autoProfileRules = new();

    private ListView autoProfilesListView = null!;
    private TextBox autoProfileProcessTextBox = null!;
    private ComboBox autoProfileComboBox = null!;
    private CheckBox autoProfileRestoreCheckBox = null!;
    private Button addAutoProfileButton = null!;
    private Button removeAutoProfileButton = null!;
    private Label autoProfileStatusLabel = null!;

    private GroupBox BuildAutoProfilesGroup()
    {
        var group = new SectionGroupBox
        {
            Name = "autoProfilesGroup",
            Text = "Auto-Profiles (Optional)",
            AccessibleName = "Auto-Profiles",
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

        var intro = UiFactory.Label(
            "Optional: trigger a Lockdown Profile when a listed process starts (for example zoom.exe). When empty, background app watching stays completely off.",
            foreColor: SystemColors.GrayText);

        autoProfilesListView = new ListView
        {
            Name = "autoProfilesListView",
            AccessibleName = "Auto-profile rules list",
            View = System.Windows.Forms.View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Height = 96,
            Margin = new Padding(0),
        };
        UiFactory.EnableDoubleBuffering(autoProfilesListView);
        autoProfilesListView.Columns.Add("Process", 160);
        autoProfilesListView.Columns.Add("Profile", 170);
        autoProfilesListView.Columns.Add("Restore on exit", 120);
        autoProfilesListView.SelectedIndexChanged += OnAutoProfileSelectionChanged;

        var fieldsRow = new RowPanel
        {
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        fieldsRow.SuspendLayout();

        var processLabel = UiFactory.Label("Process:", margin: Padding.Empty);
        autoProfileProcessTextBox = new TextBox
        {
            Name = "autoProfileProcessTextBox",
            AccessibleName = "Auto-profile process name",
            MaxLength = ConfigAutoProfileRule.MaxProcessLength,
            PlaceholderText = "e.g. zoom.exe",
            Margin = new Padding(0, 0, 6, 0),
        };

        var profileLabel = UiFactory.Label("Profile:", margin: Padding.Empty);
        autoProfileComboBox = new ComboBox
        {
            Name = "autoProfileComboBox",
            AccessibleName = "Auto-profile target profile",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = Padding.Empty,
        };

        fieldsRow.Controls.Add(processLabel);
        fieldsRow.Controls.Add(autoProfileProcessTextBox);
        fieldsRow.Controls.Add(profileLabel);
        fieldsRow.Controls.Add(autoProfileComboBox);
        fieldsRow.SetFillWeight(autoProfileProcessTextBox, 0.5f);
        fieldsRow.SetFillWeight(autoProfileComboBox, 0.5f);

        autoProfileRestoreCheckBox = new CheckBox
        {
            Name = "autoProfileRestoreCheckBox",
            Text = "Restore all when app exits",
            AccessibleName = "Restore all when app exits",
            AutoSize = true,
            Checked = true,
            Margin = new Padding(0, 0, 8, 0),
        };

        var actionsRow = new RowPanel
        {
            Wrap = true,
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        actionsRow.SuspendLayout();
        addAutoProfileButton = UiFactory.Button("Add Rule", "Add auto-profile rule", OnAddAutoProfileClicked, new Size(80, 26), Padding.Empty, name: "addAutoProfileButton");
        removeAutoProfileButton = UiFactory.Button("Remove Rule", "Remove auto-profile rule", OnRemoveAutoProfileClicked, new Size(92, 26), Padding.Empty, name: "removeAutoProfileButton");

        actionsRow.Controls.Add(autoProfileRestoreCheckBox);
        actionsRow.Controls.Add(addAutoProfileButton);
        actionsRow.Controls.Add(removeAutoProfileButton);
        actionsRow.SetFillWeight(autoProfileRestoreCheckBox, 1f);

        autoProfileStatusLabel = UiFactory.Label(
            string.Empty,
            foreColor: SystemColors.GrayText,
            accessibleName: "Auto-profile status");
        autoProfileStatusLabel.Name = "autoProfileStatusLabel";

        layout.Controls.Add(intro);
        layout.Controls.Add(autoProfilesListView);
        layout.Controls.Add(fieldsRow);
        layout.Controls.Add(actionsRow);
        layout.Controls.Add(autoProfileStatusLabel);

        group.Controls.Add(layout);
        return group;
    }

    private void LoadAutoProfilesFromConfig(ConfigDocument document)
    {
        loadedAutoProfileRules.Clear();
        autoProfileRules.Clear();
        foreach (var rule in document.GetAutoProfiles())
        {
            var copy = rule with { };
            loadedAutoProfileRules.Add(copy);
            autoProfileRules.Add(copy);
        }

        RefreshAutoProfileChoices();
        RefreshAutoProfilesListView(autoProfileRules.Count > 0 ? 0 : -1);
        UpdateAutoProfileButtons();
        UpdateAutoProfileStatusLabel(null);
    }

    private void ValidateAutoProfileRules(List<ConfigError> errors)
    {
        var definedProfileIds = profiles
            .Select(p => p.Id)
            .ToHashSet(StringComparer.Ordinal);
        var seenProcesses = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < autoProfileRules.Count; i++)
        {
            var rule = autoProfileRules[i];
            var basePath = $"$.autoProfiles[{i}]";

            if (!ConfigAutoProfileRule.IsValidProcessName(rule.Process, out var procError))
            {
                errors.Add(new ConfigError($"{basePath}.process", procError));
            }
            else
            {
                var key = ConfigAutoProfileRule.NormalizeProcessKey(rule.Process);
                if (seenProcesses.TryGetValue(key, out var first))
                {
                    errors.Add(new ConfigError(
                        $"{basePath}.process",
                        $"duplicate auto-profile process '{rule.Process}' (first used at $.autoProfiles[{first}].process)"));
                }
                else
                {
                    seenProcesses.Add(key, i);
                }
            }

            if (string.IsNullOrWhiteSpace(rule.Profile) || !definedProfileIds.Contains(rule.Profile))
            {
                errors.Add(new ConfigError(
                    $"{basePath}.profile",
                    $"auto-profile references missing profile '{rule.Profile}'"));
            }
        }
    }

    private void RefreshAutoProfileChoices()
    {
        if (autoProfileComboBox is null)
        {
            return;
        }

        var prior = (autoProfileComboBox.SelectedItem as AutoProfileOption)?.Id;
        autoProfileComboBox.BeginUpdate();
        try
        {
            autoProfileComboBox.Items.Clear();
            foreach (var profile in profiles)
            {
                autoProfileComboBox.Items.Add(new AutoProfileOption(profile.Id, $"{profile.Name} ({profile.Id})"));
            }

            if (autoProfileComboBox.Items.Count > 0)
            {
                var selected = 0;
                if (!string.IsNullOrWhiteSpace(prior))
                {
                    for (var i = 0; i < autoProfileComboBox.Items.Count; i++)
                    {
                        if (autoProfileComboBox.Items[i] is AutoProfileOption opt
                            && string.Equals(opt.Id, prior, StringComparison.Ordinal))
                        {
                            selected = i;
                            break;
                        }
                    }
                }

                autoProfileComboBox.SelectedIndex = selected;
            }
        }
        finally
        {
            autoProfileComboBox.EndUpdate();
        }

        UpdateAutoProfileButtons();
    }

    private void RefreshAutoProfilesListView(int selectIndex)
    {
        autoProfilesListView.BeginUpdate();
        try
        {
            autoProfilesListView.Items.Clear();
            foreach (var rule in autoProfileRules)
            {
                var item = new ListViewItem(rule.Process);
                item.SubItems.Add(rule.Profile);
                item.SubItems.Add(rule.RestoreOnExit ? "Yes" : "No");
                autoProfilesListView.Items.Add(item);
            }

            if (selectIndex >= 0 && selectIndex < autoProfilesListView.Items.Count)
            {
                autoProfilesListView.Items[selectIndex].Selected = true;
            }
        }
        finally
        {
            autoProfilesListView.EndUpdate();
        }
    }

    private void OnAutoProfileSelectionChanged(object? sender, EventArgs e)
    {
        UpdateAutoProfileButtons();
        var index = SelectedAutoProfileIndex;
        if (index >= 0 && index < autoProfileRules.Count)
        {
            var rule = autoProfileRules[index];
            autoProfileProcessTextBox.Text = rule.Process;
            autoProfileRestoreCheckBox.Checked = rule.RestoreOnExit;
            for (var i = 0; i < autoProfileComboBox.Items.Count; i++)
            {
                if (autoProfileComboBox.Items[i] is AutoProfileOption opt
                    && string.Equals(opt.Id, rule.Profile, StringComparison.Ordinal))
                {
                    autoProfileComboBox.SelectedIndex = i;
                    break;
                }
            }
        }
    }

    private void OnAddAutoProfileClicked(object? sender, EventArgs e)
    {
        if (autoProfileRules.Count >= ConfigAutoProfileRule.MaxRules)
        {
            UpdateAutoProfileStatusLabel($"Maximum of {ConfigAutoProfileRule.MaxRules} auto-profile rules reached.", isError: true);
            return;
        }

        var rawProcess = autoProfileProcessTextBox.Text;
        if (!ConfigAutoProfileRule.IsValidProcessName(rawProcess, out var procError))
        {
            UpdateAutoProfileStatusLabel(procError, isError: true);
            return;
        }

        if (autoProfileComboBox.SelectedItem is not AutoProfileOption selectedProfile)
        {
            UpdateAutoProfileStatusLabel("Create or select a Lockdown Profile first.", isError: true);
            return;
        }

        var key = ConfigAutoProfileRule.NormalizeProcessKey(rawProcess);
        if (autoProfileRules.Any(r => string.Equals(
            ConfigAutoProfileRule.NormalizeProcessKey(r.Process),
            key,
            StringComparison.OrdinalIgnoreCase)))
        {
            UpdateAutoProfileStatusLabel($"'{rawProcess.Trim()}' already has an auto-profile rule.", isError: true);
            return;
        }

        var rule = new ConfigAutoProfileRule
        {
            Process = rawProcess.Trim().ToLowerInvariant(),
            Profile = selectedProfile.Id,
            RestoreOnExit = autoProfileRestoreCheckBox.Checked,
        };

        autoProfileRules.Add(rule);
        RefreshAutoProfilesListView(autoProfileRules.Count - 1);
        autoProfileProcessTextBox.Text = string.Empty;
        UpdateAutoProfileButtons();
        UpdateAutoProfileStatusLabel($"Added rule: {rule.Process} -> {rule.Profile}. Save to enable watching.");
        UpdateDirtyState();
    }

    private void OnRemoveAutoProfileClicked(object? sender, EventArgs e)
    {
        var index = SelectedAutoProfileIndex;
        if (index < 0 || index >= autoProfileRules.Count)
        {
            return;
        }

        var removed = autoProfileRules[index];
        autoProfileRules.RemoveAt(index);
        var nextIndex = autoProfileRules.Count == 0 ? -1 : Math.Min(index, autoProfileRules.Count - 1);
        RefreshAutoProfilesListView(nextIndex);
        UpdateAutoProfileButtons();
        UpdateAutoProfileStatusLabel($"Removed auto-profile rule for '{removed.Process}'.");
        UpdateDirtyState();
    }

    private int SelectedAutoProfileIndex =>
        autoProfilesListView.SelectedIndices.Count > 0 ? autoProfilesListView.SelectedIndices[0] : -1;

    private void UpdateAutoProfileButtons()
    {
        if (addAutoProfileButton is null || removeAutoProfileButton is null)
        {
            return;
        }

        addAutoProfileButton.Enabled = autoProfileComboBox.Items.Count > 0;
        removeAutoProfileButton.Enabled = SelectedAutoProfileIndex >= 0 && SelectedAutoProfileIndex < autoProfileRules.Count;
    }

    private void UpdateAutoProfileStatusLabel(string? message, bool isError = false)
    {
        if (autoProfileStatusLabel is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            UiThemeApplier.UpdateSemanticForeColor(autoProfileStatusLabel, SystemColors.GrayText);
            autoProfileStatusLabel.Text = autoProfileRules.Count == 0
                ? "No auto-profile rules configured (app watcher off)."
                : $"{autoProfileRules.Count} auto-profile rule(s) configured.";
            return;
        }

        UiThemeApplier.UpdateSemanticForeColor(
            autoProfileStatusLabel,
            isError ? UiThemeApplier.ErrorSemanticColor : SystemColors.GrayText);
        autoProfileStatusLabel.Text = message;
    }

    private bool AutoProfilesDifferFromLoaded()
    {
        if (autoProfileRules.Count != loadedAutoProfileRules.Count)
        {
            return true;
        }

        for (var i = 0; i < autoProfileRules.Count; i++)
        {
            var a = autoProfileRules[i];
            var b = loadedAutoProfileRules[i];
            if (!string.Equals(a.Process, b.Process, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(a.Profile, b.Profile, StringComparison.Ordinal)
                || a.RestoreOnExit != b.RestoreOnExit)
            {
                return true;
            }
        }

        return false;
    }

    private void DisposeAutoProfileHandlers()
    {
        autoProfilesListView.SelectedIndexChanged -= OnAutoProfileSelectionChanged;
        addAutoProfileButton.Click -= OnAddAutoProfileClicked;
        removeAutoProfileButton.Click -= OnRemoveAutoProfileClicked;
    }

    private sealed record AutoProfileOption(string Id, string Display)
    {
        public override string ToString() => Display;
    }
}
