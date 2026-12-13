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
        var group = new GroupBox
        {
            Name = "autoProfilesGroup",
            Text = "Auto-Profiles (Optional)",
            AccessibleName = "Auto-Profiles",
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
            RowCount = 4,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        for (var i = 0; i < 4; i++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        var intro = new Label
        {
            Text = "Optional: trigger a Lockdown Profile when a listed process starts (for example zoom.exe). When empty, background app watching stays completely off.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 0, 0, 6),
        };
        wrappingLabels.Add(intro);

        autoProfilesListView = new ListView
        {
            Name = "autoProfilesListView",
            AccessibleName = "Auto-profile rules list",
            Dock = DockStyle.Top,
            View = System.Windows.Forms.View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Height = 84,
            Margin = new Padding(0, 0, 0, 6),
        };
        autoProfilesListView.Columns.Add("Process", 160);
        autoProfilesListView.Columns.Add("Profile", 170);
        autoProfilesListView.Columns.Add("Restore on exit", 120);
        autoProfilesListView.SelectedIndexChanged += OnAutoProfileSelectionChanged;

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

        var processLabel = new Label
        {
            Text = "Process:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };
        autoProfileProcessTextBox = new TextBox
        {
            Name = "autoProfileProcessTextBox",
            AccessibleName = "Auto-profile process name",
            Dock = DockStyle.Fill,
            MaxLength = ConfigAutoProfileRule.MaxProcessLength,
            PlaceholderText = "e.g. zoom.exe",
            Margin = new Padding(0, 2, 10, 4),
        };

        var profileLabel = new Label
        {
            Text = "Profile:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 6, 4),
        };
        autoProfileComboBox = new ComboBox
        {
            Name = "autoProfileComboBox",
            AccessibleName = "Auto-profile target profile",
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(0, 2, 0, 4),
        };

        autoProfileRestoreCheckBox = new CheckBox
        {
            Name = "autoProfileRestoreCheckBox",
            Text = "Restore all when app exits",
            AccessibleName = "Restore all when app exits",
            AutoSize = true,
            Checked = true,
            Margin = new Padding(0, 4, 8, 2),
        };

        var buttonsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        addAutoProfileButton = new Button
        {
            Name = "addAutoProfileButton",
            Text = "Add Rule",
            AccessibleName = "Add auto-profile rule",
            AutoSize = true,
            MinimumSize = new Size(80, 26),
            Margin = new Padding(0, 0, 6, 0),
        };
        addAutoProfileButton.Click += OnAddAutoProfileClicked;

        removeAutoProfileButton = new Button
        {
            Name = "removeAutoProfileButton",
            Text = "Remove Rule",
            AccessibleName = "Remove auto-profile rule",
            AutoSize = true,
            MinimumSize = new Size(92, 26),
            Margin = new Padding(0),
        };
        removeAutoProfileButton.Click += OnRemoveAutoProfileClicked;

        buttonsFlow.Controls.Add(addAutoProfileButton);
        buttonsFlow.Controls.Add(removeAutoProfileButton);

        editorGrid.Controls.Add(processLabel, 0, 0);
        editorGrid.Controls.Add(autoProfileProcessTextBox, 1, 0);
        editorGrid.Controls.Add(profileLabel, 2, 0);
        editorGrid.Controls.Add(autoProfileComboBox, 3, 0);
        editorGrid.Controls.Add(autoProfileRestoreCheckBox, 1, 1);
        editorGrid.Controls.Add(buttonsFlow, 3, 1);

        autoProfileStatusLabel = new Label
        {
            Name = "autoProfileStatusLabel",
            AccessibleName = "Auto-profile status",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0),
        };
        wrappingLabels.Add(autoProfileStatusLabel);

        layout.Controls.Add(intro, 0, 0);
        layout.Controls.Add(autoProfilesListView, 0, 1);
        layout.Controls.Add(editorGrid, 0, 2);
        layout.Controls.Add(autoProfileStatusLabel, 0, 3);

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
