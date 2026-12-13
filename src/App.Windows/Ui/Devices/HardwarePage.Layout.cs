using System.Globalization;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui.Devices;

public sealed partial class HardwarePage
{
    public HardwarePage(ISettingsHostServices services, IHardwareInventoryProbe? probe = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;
        this.probe = probe ?? new WindowsHardwareInventoryProbe();

        sectionTitleFont = new Font(Font, FontStyle.Bold);
        badgeFont = new Font(Font, FontStyle.Bold);
        familySections = new Dictionary<ConfigDeviceKind, FamilySectionControls>(
            ActionStatusSnapshot.V1Families.Count);

        SuspendLayout();

        AutoScaleMode = AutoScaleMode.Dpi;
        AccessibleName = "Hardware";

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var headerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        headerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        headerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        headerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        headerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var titleLabel = new Label
        {
            Text = "Hardware, Targeting & Persistence",
            Font = sectionTitleFont,
            ForeColor = SystemColors.ControlText,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 12, 2),
            AccessibleName = "Hardware page heading",
        };

        probeStatusLabel = new Label
        {
            Text = "Hardware scan pending.",
            ForeColor = SystemColors.GrayText,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 12, 0),
            AccessibleName = "Hardware scan status",
        };

        refreshButton = new Button
        {
            Text = "&Refresh",
            AccessibleName = "Refresh hardware",
            AutoSize = true,
            MinimumSize = new Size(92, 28),
            Anchor = AnchorStyles.Right | AnchorStyles.Top,
            TabIndex = 0,
            Margin = new Padding(0),
        };
        refreshButton.Click += OnRefreshClicked;

        headerLayout.Controls.Add(titleLabel, 0, 0);
        headerLayout.Controls.Add(probeStatusLabel, 0, 1);
        headerLayout.Controls.Add(refreshButton, 1, 0);
        headerLayout.SetRowSpan(refreshButton, 2);

        noticeBannerLabel = new Label
        {
            Text =
                "Target All matching devices (auto) or pick a specific default device per family (per-action overrides can also be set in Shortcuts). " +
                "Stay-off persistence flags keep a family off across clean exit or reboot until End Lockdown / Restore All (--restore) runs.",
            AutoSize = true,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            Margin = new Padding(0),
            AccessibleName = "Hardware targeting notice",
        };

        noticeBannerPanel = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            Margin = new Padding(0, 8, 0, 6),
            Padding = new Padding(10, 8, 10, 8),
            AccessibleName = "Hardware targeting notice banner",
        };
        noticeBannerPanel.Controls.Add(noticeBannerLabel);
        noticeBannerPanel.SizeChanged += OnLayoutWidthChanged;

        networkPersistenceBannerLabel = new Label
        {
            Text =
                "Warning: Keeping WiFi or Ethernet off across exit or reboot can leave this PC offline after restarting. " +
                "Use End Lockdown / Restore All or run Device Control with --restore to re-enable persisted network adapters.",
            AutoSize = true,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            Margin = new Padding(0),
            AccessibleName = "Network persistence warning",
        };

        networkPersistenceBannerPanel = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(10, 8, 10, 8),
            Visible = false,
            AccessibleName = "Network persistence warning banner",
        };
        networkPersistenceBannerPanel.Controls.Add(networkPersistenceBannerLabel);
        networkPersistenceBannerPanel.SizeChanged += OnLayoutWidthChanged;

        scrollPanel = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Margin = new Padding(0),
            Padding = new Padding(0),
            TabIndex = 1,
            AccessibleName = "Hardware families list",
        };
        scrollPanel.SizeChanged += OnLayoutWidthChanged;

        familiesStack = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = ActionStatusSnapshot.V1Families.Count,
            Margin = new Padding(0),
            Padding = new Padding(0, 0, 4, 0),
        };
        familiesStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        for (var i = 0; i < ActionStatusSnapshot.V1Families.Count; i++)
        {
            var family = ActionStatusSnapshot.V1Families[i];
            familiesStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var section = CreateFamilySection(family);
            familySections[family] = section;
            familiesStack.Controls.Add(section.Container, 0, i);
        }

        scrollPanel.Controls.Add(familiesStack);

        rootLayout.Controls.Add(headerLayout, 0, 0);
        rootLayout.Controls.Add(noticeBannerPanel, 0, 1);
        rootLayout.Controls.Add(networkPersistenceBannerPanel, 0, 2);
        rootLayout.Controls.Add(scrollPanel, 0, 3);

        Controls.Add(rootLayout);

        ResumeLayout(performLayout: true);

        UpdateWrapWidths();
        ApplyStatusSnapshot(this.services.StatusTracker.GetSnapshot());
        this.services.StatusTracker.Changed += OnStatusTrackerChanged;
    }

    public override string PageId => "hardware";

    public override string Title => "Hardware";

    public override int SortOrder => 40;

    public bool IsRefreshing => isRefreshing;

    private FamilySectionControls CreateFamilySection(ConfigDeviceKind family)
    {
        var displayName = FormatFamilyDisplayName(family);

        var card = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 4,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(10, 8, 10, 8),
            AccessibleName = $"{displayName} hardware section",
        };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var headerRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 4),
            Padding = new Padding(0),
        };
        headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        headerRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var titleLabel = new Label
        {
            Text = displayName,
            Font = sectionTitleFont,
            ForeColor = SystemColors.WindowText,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 12, 0),
        };

        var verifiedLabel = new Label
        {
            Text = "Verified: Unknown",
            Font = badgeFont,
            ForeColor = SystemColors.ControlDarkDark,
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            TextAlign = ContentAlignment.MiddleRight,
            Margin = new Padding(0),
            AccessibleName = $"Verified status for {displayName}",
        };

        headerRow.Controls.Add(titleLabel, 0, 0);
        headerRow.Controls.Add(verifiedLabel, 1, 0);

        var warningLabel = new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            Margin = new Padding(0),
            AccessibleName = $"Warning for {displayName}",
        };

        var warningPanel = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Info,
            ForeColor = SystemColors.InfoText,
            Margin = new Padding(0, 2, 0, 4),
            Padding = new Padding(8, 4, 8, 4),
            Visible = false,
            AccessibleName = $"Warning banner for {displayName}",
        };
        warningPanel.Controls.Add(warningLabel);

        var controlsLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 2,
            Margin = new Padding(0, 2, 0, 6),
            Padding = new Padding(0),
        };
        controlsLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controlsLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        controlsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        controlsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var targetLabel = new Label
        {
            Text = "Default target:",
            ForeColor = SystemColors.WindowText,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 8, 4),
        };

        var targetComboBox = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = $"Target device for {displayName}",
            Margin = new Padding(0, 0, 0, 4),
            Tag = family,
        };
        targetComboBox.SelectedIndexChanged += OnFamilyTargetChanged;

        var persistenceFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        var cleanExitCheckBox = new CheckBox
        {
            Text = "Keep off on clean exit",
            ForeColor = SystemColors.WindowText,
            AutoSize = true,
            Margin = new Padding(0, 2, 16, 0),
            AccessibleName = $"Keep {displayName} off on clean exit",
            Tag = family,
        };
        cleanExitCheckBox.CheckedChanged += OnFamilyPersistenceChanged;

        var crashRebootCheckBox = new CheckBox
        {
            Text = "Keep off after crash / reboot",
            ForeColor = SystemColors.WindowText,
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 0),
            AccessibleName = $"Keep {displayName} off after crash or reboot",
            Tag = family,
        };
        crashRebootCheckBox.CheckedChanged += OnFamilyPersistenceChanged;

        persistenceFlow.Controls.Add(cleanExitCheckBox);
        persistenceFlow.Controls.Add(crashRebootCheckBox);

        controlsLayout.Controls.Add(targetLabel, 0, 0);
        controlsLayout.Controls.Add(targetComboBox, 1, 0);
        controlsLayout.Controls.Add(persistenceFlow, 0, 1);
        controlsLayout.SetColumnSpan(persistenceFlow, 2);

        var devicesPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0),
            AccessibleName = $"Detected devices for {displayName}",
        };
        devicesPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        devicesPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        devicesPanel.Controls.Add(
            new Label
            {
                Text = "Waiting for initial scan...",
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(0, 2, 0, 2),
            },
            0,
            0);

        card.Controls.Add(headerRow, 0, 0);
        card.Controls.Add(warningPanel, 0, 1);
        card.Controls.Add(controlsLayout, 0, 2);
        card.Controls.Add(devicesPanel, 0, 3);

        var section = new FamilySectionControls(
            card,
            verifiedLabel,
            warningPanel,
            warningLabel,
            targetComboBox,
            cleanExitCheckBox,
            crashRebootCheckBox,
            devicesPanel);

        PopulateTargetComboBox(section, Array.Empty<HardwareDeviceEntry>(), selectedSelector: null);
        return section;
    }

    private static void PopulateTargetComboBox(
        FamilySectionControls section,
        IReadOnlyList<HardwareDeviceEntry> devices,
        string? selectedSelector)
    {
        var combo = section.TargetComboBox;
        combo.BeginUpdate();
        try
        {
            combo.Items.Clear();
            combo.Items.Add(TargetChoice.Auto);

            var matchedIndex = 0;
            foreach (var device in devices)
            {
                var choice = new TargetChoice(device.Id, $"{device.Name} ({device.StateLabel}) [{device.Id}]");
                var index = combo.Items.Add(choice);

                if (selectedSelector is not null &&
                    (string.Equals(device.Id, selectedSelector, StringComparison.OrdinalIgnoreCase)
                     || string.Equals(device.Name, selectedSelector, StringComparison.OrdinalIgnoreCase)))
                {
                    matchedIndex = index;
                }
            }

            if (selectedSelector is not null && matchedIndex == 0)
            {
                matchedIndex = combo.Items.Add(
                    new TargetChoice(selectedSelector, $"{selectedSelector} (saved — not currently detected)"));
            }

            combo.SelectedIndex = matchedIndex;
        }
        finally
        {
            combo.EndUpdate();
        }
    }
}
