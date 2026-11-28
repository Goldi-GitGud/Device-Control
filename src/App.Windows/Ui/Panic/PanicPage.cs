using System.ComponentModel;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Panic;

/// <summary>
/// Settings page for editing which device families are included in <c>panic.all</c>.
/// </summary>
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

    private readonly Dictionary<ConfigPanicCategory, CheckBox> categoryCheckBoxes = new();
    private readonly List<Label> wrappingLabels = new();
    private readonly HashSet<ConfigPanicCategory> loadedCategories = new();
    private readonly Font headingFont;

    private readonly Label introLabel;
    private readonly Panel connectivityWarningBanner;
    private readonly Label connectivityWarningLabel;
    private readonly Panel emptySelectionBanner;
    private readonly Label emptySelectionLabel;
    private readonly Button resetDefaultsButton;
    private bool suppressCategoryChangeEvents;

    /// <summary>
    /// Initializes the panic membership editor page.
    /// </summary>
    public PanicPage(ISettingsHostServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AutoScroll = true;
        headingFont = new Font(Font, FontStyle.Bold);

        SuspendLayout();

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        var titleLabel = new Label
        {
            Text = "Panic Action Membership (panic.all)",
            Font = headingFont,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
            AccessibleName = "Panic section heading",
        };
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.Controls.Add(titleLabel, 0, 0);

        introLabel = new Label
        {
            Text = "Select the device families turned off when panic.all runs. Recorded devices are restored by panic.restore, when the app exits cleanly, or automatically by the LocalSystem service after a crash or reboot.",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 10),
            AccessibleName = "Panic section description",
        };
        wrappingLabels.Add(introLabel);
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.Controls.Add(introLabel, 0, 1);

        connectivityWarningLabel = new Label
        {
            Text = "Warning: Including WiFi or Ethernet will cut active network connectivity when panic.all runs. Use panic.restore or exit the app cleanly so the LocalSystem service restores your network adapters.",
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
            Text = "Note: No device families are selected. This configuration is valid, and panic.all will have no enabled categories to turn off.",
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            AccessibleName = "Empty panic selection message",
        };
        emptySelectionBanner = CreateBannerPanel(
            name: "emptySelectionBanner",
            accessibleName: "Empty panic selection note",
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
            Margin = new Padding(0, 10, 0, 0),
        };
        resetDefaultsButton.Click += OnResetDefaultsClicked;

        var actionsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        actionsFlow.Controls.Add(resetDefaultsButton);
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.Controls.Add(actionsFlow, 0, 5);

        Controls.Add(rootLayout);
        SizeChanged += OnPageSizeChanged;

        ApplyDefaultsWithoutDirty();
        UpdateWrapWidths();
        ResumeLayout(performLayout: true);
    }

    /// <inheritdoc />
    public override string PageId => "panic";

    /// <inheritdoc />
    public override string Title => "Panic";

    /// <inheritdoc />
    public override int SortOrder => 30;

    /// <summary>
    /// Returns the currently checked device families in canonical <see cref="ConfigPanicCategory"/> order.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<ConfigPanicCategory> SelectedCategories => GetSelectedCategories();

    /// <inheritdoc />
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
        });
    }

    /// <inheritdoc />
    public override IReadOnlyList<ConfigError> ValidatePage() => Array.Empty<ConfigError>();

    /// <inheritdoc />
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
        };
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SizeChanged -= OnPageSizeChanged;
            resetDefaultsButton.Click -= OnResetDefaultsClicked;

            foreach (var checkBox in categoryCheckBoxes.Values)
            {
                checkBox.CheckedChanged -= OnCategoryCheckedChanged;
            }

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

    private static Panel CreateBannerPanel(string name, string accessibleName, Label label)
    {
        var panel = new Panel
        {
            Name = name,
            AccessibleName = accessibleName,
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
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
        var dirty = false;
        foreach (var (category, checkBox) in categoryCheckBoxes)
        {
            if (checkBox.Checked != loadedCategories.Contains(category))
            {
                dirty = true;
                break;
            }
        }

        SetDirty(dirty);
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
}
