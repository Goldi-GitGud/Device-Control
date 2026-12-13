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

        AutoScaleMode = AutoScaleMode.Dpi;
        AccessibleName = "Hardware";
        UiFactory.EnableDoubleBuffering(this);

        var rootLayout = new StackPanel
        {
            Dock = DockStyle.Fill,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.SuspendLayout();

        var headerText = new StackPanel
        {
            Spacing = 2,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        headerText.SuspendLayout();

        var titleLabel = UiFactory.Label(
            "Hardware, Targeting & Persistence",
            font: sectionTitleFont,
            foreColor: SystemColors.ControlText,
            accessibleName: "Hardware page heading");

        probeStatusLabel = UiFactory.Label(
            "Hardware scan pending.",
            foreColor: SystemColors.GrayText,
            accessibleName: "Hardware scan status");

        headerText.Controls.Add(titleLabel);
        headerText.Controls.Add(probeStatusLabel);

        refreshButton = UiFactory.Button(
            "&Refresh",
            "Refresh hardware",
            OnRefreshClicked,
            minSize: new Size(92, 28),
            margin: new Padding(0),
            tabIndex: 0);

        var headerLayout = new RowPanel
        {
            Spacing = 12,
            VerticalCenter = false,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        headerLayout.SuspendLayout();
        headerLayout.Controls.Add(headerText);
        headerLayout.Controls.Add(refreshButton);
        headerLayout.SetFillWeight(headerText, 1f);

        noticeBannerPanel = UiFactory.NoticeBanner(
            "Target All matching devices (auto) or pick a specific default device per family (per-action overrides can also be set in Shortcuts). " +
            "Stay-off persistence flags keep a family off across clean exit or reboot until End Lockdown / Restore All (--restore) runs.",
            "Hardware targeting notice banner",
            "Hardware targeting notice",
            out noticeBannerLabel,
            margin: new Padding(0, 2, 0, 0));

        networkPersistenceBannerPanel = UiFactory.NoticeBanner(
            "Warning: Keeping WiFi or Ethernet off across exit or reboot can leave this PC offline after restarting. " +
            "Use End Lockdown / Restore All or run Device Control with --restore to re-enable persisted network adapters.",
            "Network persistence warning banner",
            "Network persistence warning",
            out networkPersistenceBannerLabel,
            margin: new Padding(0),
            visible: false);

        familiesStack = new StackPanel
        {
            AutoScroll = true,
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0, 0, 4, 0),
            TabIndex = 1,
            AccessibleName = "Hardware families list",
        };
        familiesStack.SuspendLayout();

        foreach (var family in ActionStatusSnapshot.V1Families)
        {
            var section = CreateFamilySection(family);
            familySections[family] = section;
            familiesStack.Controls.Add(section.Container);
        }

        rootLayout.Controls.Add(headerLayout);
        rootLayout.Controls.Add(noticeBannerPanel);
        rootLayout.Controls.Add(networkPersistenceBannerPanel);
        rootLayout.Controls.Add(familiesStack);
        rootLayout.FillChild = familiesStack;

        Controls.Add(rootLayout);

        UiFactory.ResumeLayoutRecursive(this, performLayout: false);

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

        var card = new StackPanel
        {
            AccessibleName = $"{displayName} hardware section",
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            Padding = new Padding(12, 10, 12, 10),
            Spacing = 6,
            Margin = new Padding(0),
        };
        card.SuspendLayout();

        var headerRow = new RowPanel
        {
            BackColor = SystemColors.Window,
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        headerRow.SuspendLayout();

        var titleLabel = UiFactory.Label(
            displayName,
            font: sectionTitleFont,
            foreColor: SystemColors.WindowText);

        var verifiedLabel = UiFactory.Label(
            "Verified: Unknown",
            font: badgeFont,
            foreColor: SystemColors.ControlDarkDark,
            accessibleName: $"Verified status for {displayName}");
        verifiedLabel.TextAlign = ContentAlignment.MiddleRight;

        headerRow.Controls.Add(titleLabel);
        headerRow.Controls.Add(verifiedLabel);
        headerRow.SetFillWeight(titleLabel, 1f);

        var warningPanel = UiFactory.NoticeBanner(
            string.Empty,
            $"Warning banner for {displayName}",
            $"Warning for {displayName}",
            out var warningLabel,
            margin: new Padding(0),
            padding: new Padding(8, 4, 8, 4),
            visible: false);

        var targetRow = new RowPanel
        {
            BackColor = SystemColors.Window,
            Spacing = 8,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        targetRow.SuspendLayout();

        var targetLabel = UiFactory.Label(
            "Default target:",
            foreColor: SystemColors.WindowText);

        var targetComboBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = $"Target device for {displayName}",
            MinimumSize = new Size(180, 0),
            Tag = family,
        };
        targetComboBox.SelectedIndexChanged += OnFamilyTargetChanged;

        targetRow.Controls.Add(targetLabel);
        targetRow.Controls.Add(targetComboBox);
        targetRow.SetFillWeight(targetComboBox, 1f);

        var persistenceRow = new RowPanel
        {
            BackColor = SystemColors.Window,
            Wrap = true,
            Spacing = 16,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        persistenceRow.SuspendLayout();

        var cleanExitCheckBox = UiFactory.CheckBox(
            "Keep off on clean exit",
            $"Keep {displayName} off on clean exit",
            OnFamilyPersistenceChanged,
            tag: family,
            foreColor: SystemColors.WindowText);

        var crashRebootCheckBox = UiFactory.CheckBox(
            "Keep off after crash / reboot",
            $"Keep {displayName} off after crash or reboot",
            OnFamilyPersistenceChanged,
            tag: family,
            foreColor: SystemColors.WindowText);

        persistenceRow.Controls.Add(cleanExitCheckBox);
        persistenceRow.Controls.Add(crashRebootCheckBox);

        var devicesPanel = new StackPanel
        {
            AccessibleName = $"Detected devices for {displayName}",
            BackColor = SystemColors.Window,
            Spacing = 2,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        devicesPanel.SuspendLayout();
        devicesPanel.Controls.Add(
            UiFactory.Label(
                "Waiting for initial scan...",
                foreColor: SystemColors.GrayText));

        card.Controls.Add(headerRow);
        card.Controls.Add(warningPanel);
        card.Controls.Add(targetRow);
        card.Controls.Add(persistenceRow);
        card.Controls.Add(devicesPanel);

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
