using System.Globalization;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui.Devices;

public sealed class HardwarePage : SettingsPageBase
{
    private readonly ISettingsHostServices services;
    private readonly IHardwareInventoryProbe probe;

    private readonly Font sectionTitleFont;
    private readonly Font badgeFont;
    private readonly Panel noticeBannerPanel;
    private readonly Label noticeBannerLabel;
    private readonly Panel networkPersistenceBannerPanel;
    private readonly Label networkPersistenceBannerLabel;
    private readonly Label probeStatusLabel;
    private readonly Button refreshButton;
    private readonly Panel scrollPanel;
    private readonly TableLayoutPanel familiesStack;
    private readonly Dictionary<ConfigDeviceKind, FamilySectionControls> familySections;

    private CancellationTokenSource? activeRefreshCts;
    private long refreshGeneration;
    private bool isRefreshing;
    private bool hasCompletedProbe;
    private bool suppressControlEvents;
    private bool disposed;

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

    public override void LoadFromConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ExecuteLoad(() =>
        {
            var targets = document.Settings.EffectiveDeviceTargets();
            var persistence = document.Settings.EffectivePersistence();

            suppressControlEvents = true;
            try
            {
                foreach (var (family, section) in familySections)
                {
                    var configuredTarget = targets.ForFamily(family);
                    section.SelectedSelector = configuredTarget;
                    PopulateTargetComboBox(section, section.LatestDevices, configuredTarget);

                    var familyPersistence = persistence.ForFamily(family);
                    section.CleanExitCheckBox.Checked = familyPersistence.StayOffOnCleanExit;
                    section.CrashRebootCheckBox.Checked = familyPersistence.StayOffAfterCrashOrReboot;
                }

                UpdateNetworkPersistenceWarning();
            }
            finally
            {
                suppressControlEvents = false;
            }
        });
    }

    public override ConfigDocument ApplyToConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var targetsBuilder = ConfigDeviceTargets.Empty;
        var persistenceBuilder = ConfigPersistence.Default;

        foreach (var (family, section) in familySections)
        {
            targetsBuilder = targetsBuilder.WithFamily(family, section.SelectedSelector);
            persistenceBuilder = persistenceBuilder.WithFamily(
                family,
                new ConfigFamilyPersistence
                {
                    StayOffOnCleanExit = section.CleanExitCheckBox.Checked,
                    StayOffAfterCrashOrReboot = section.CrashRebootCheckBox.Checked,
                });
        }

        var preservedVirtualCamera = document.Settings.DeviceTargets?.VirtualCamera;
        targetsBuilder = targetsBuilder.WithVirtualCamera(preservedVirtualCamera);

        var nextTargets = targetsBuilder.Normalized();
        if (!nextTargets.HasAnyTarget)
        {
            nextTargets = null;
        }

        ConfigPersistence? nextPersistence = persistenceBuilder.HasAnyPersistence
            ? persistenceBuilder
            : null;

        if (Equals(document.Settings.DeviceTargets, nextTargets)
            && Equals(document.Settings.Persistence, nextPersistence))
        {
            return document;
        }

        return document with
        {
            Settings = document.Settings with
            {
                DeviceTargets = nextTargets,
                Persistence = nextPersistence,
            },
        };
    }

    public override void OnNavigatedTo()
    {
        base.OnNavigatedTo();
        _ = RefreshAsync();
    }

    public override void OnNavigatedFrom()
    {
        var wasRefreshing = isRefreshing;
        CancelActiveRefresh();
        if (!IsDisposed && !Disposing && !disposed)
        {
            isRefreshing = false;
            if (wasRefreshing)
            {
                probeStatusLabel.Text = hasCompletedProbe
                    ? "Hardware scan cancelled."
                    : "Hardware scan paused.";
            }
        }

        base.OnNavigatedFrom();
    }

    public Task RefreshAsync()
    {
        if (IsDisposed || Disposing || disposed)
        {
            return Task.CompletedTask;
        }

        var localCts = BeginNewRefresh();
        var generation = refreshGeneration;
        return ExecuteRefreshAsync(localCts, generation);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!IsDisposed && !Disposing && !disposed)
        {
            ApplyStatusSnapshot(services.StatusTracker.GetSnapshot());
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            services.StatusTracker.Changed -= OnStatusTrackerChanged;
            refreshButton.Click -= OnRefreshClicked;
            noticeBannerPanel.SizeChanged -= OnLayoutWidthChanged;
            networkPersistenceBannerPanel.SizeChanged -= OnLayoutWidthChanged;
            scrollPanel.SizeChanged -= OnLayoutWidthChanged;

            foreach (var section in familySections.Values)
            {
                section.TargetComboBox.SelectedIndexChanged -= OnFamilyTargetChanged;
                section.CleanExitCheckBox.CheckedChanged -= OnFamilyPersistenceChanged;
                section.CrashRebootCheckBox.CheckedChanged -= OnFamilyPersistenceChanged;
            }

            CancelActiveRefresh();
            sectionTitleFont.Dispose();
            badgeFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private async Task ExecuteRefreshAsync(CancellationTokenSource localCts, long generation)
    {
        var token = localCts.Token;
        PostToUi(() => SetRefreshingState(true, "Scanning hardware..."), () => disposed);

        try
        {
            var snapshot = await probe.ProbeAsync(token);

            if (IsInvalidated(localCts, generation))
            {
                return;
            }

            PostToUi(() =>
            {
                if (IsInvalidated(localCts, generation))
                {
                    return;
                }

                ApplyInventorySnapshot(snapshot);
            }, () => disposed);
        }
        catch (OperationCanceledException)
        {
            if (IsInvalidated(localCts, generation))
            {
                return;
            }

            PostToUi(() =>
            {
                if (IsInvalidated(localCts, generation))
                {
                    return;
                }

                probeStatusLabel.Text = "Hardware scan cancelled.";
            }, () => disposed);
        }
        catch (Exception ex)
        {
            if (IsInvalidated(localCts, generation))
            {
                return;
            }

            PostToUi(() =>
            {
                if (IsInvalidated(localCts, generation))
                {
                    return;
                }

                probeStatusLabel.Text = $"Hardware scan failed: {ex.Message}";
            }, () => disposed);
        }
        finally
        {
            if (ReferenceEquals(activeRefreshCts, localCts))
            {
                activeRefreshCts = null;
            }

            if (generation == refreshGeneration && !IsDisposed && !Disposing && !disposed)
            {
                PostToUi(() =>
                {
                    if (generation == refreshGeneration && !IsDisposed && !Disposing && !disposed)
                    {
                        isRefreshing = false;
                    }
                }, () => disposed);
            }

            localCts.Dispose();
        }
    }

    private CancellationTokenSource BeginNewRefresh()
    {
        CancelActiveRefresh();
        refreshGeneration++;
        var next = new CancellationTokenSource();
        activeRefreshCts = next;
        return next;
    }

    private void CancelActiveRefresh()
    {
        var existing = activeRefreshCts;
        activeRefreshCts = null;
        if (existing is null)
        {
            return;
        }

        try
        {
            existing.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private bool IsInvalidated(CancellationTokenSource localCts, long generation) =>
        disposed || IsDisposed || Disposing || localCts.IsCancellationRequested || generation != refreshGeneration;

    private void SetRefreshingState(bool refreshing, string statusText)
    {
        if (disposed || IsDisposed || Disposing)
        {
            return;
        }

        isRefreshing = refreshing;
        probeStatusLabel.Text = statusText;
    }

    private void OnStatusTrackerChanged(ActionStatusSnapshot snapshot) =>
        PostToUi(() => ApplyStatusSnapshot(snapshot), () => disposed);

    private void ApplyStatusSnapshot(ActionStatusSnapshot snapshot)
    {
        if (disposed || IsDisposed || Disposing)
        {
            return;
        }

        foreach (var family in ActionStatusSnapshot.V1Families)
        {
            if (!familySections.TryGetValue(family, out var section))
            {
                continue;
            }

            var status = snapshot.Families.TryGetValue(family, out var found)
                ? found
                : DeviceFamilyStatus.Unknown(family);

            section.VerifiedStatusLabel.Text = FormatVerifiedStatus(status);
        }
    }

    private void ApplyInventorySnapshot(HardwareInventorySnapshot snapshot)
    {
        if (disposed || IsDisposed || Disposing)
        {
            return;
        }

        hasCompletedProbe = true;
        isRefreshing = false;

        var probedTime = snapshot.ProbedAt == DateTimeOffset.MinValue
            ? "completed"
            : snapshot.ProbedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        probeStatusLabel.Text = $"Last scanned: {probedTime}";

        familiesStack.SuspendLayout();
        try
        {
            foreach (var family in ActionStatusSnapshot.V1Families)
            {
                if (!familySections.TryGetValue(family, out var section))
                {
                    continue;
                }

                var inventory = snapshot.GetFamily(family);
                section.LatestDevices = inventory.Devices;
                RenderFamilyInventory(section, inventory);
                suppressControlEvents = true;
                try
                {
                    PopulateTargetComboBox(section, inventory.Devices, section.SelectedSelector);
                }
                finally
                {
                    suppressControlEvents = false;
                }
            }

            UpdateWrapWidths();
        }
        finally
        {
            familiesStack.ResumeLayout(performLayout: true);
        }
    }

    private void RenderFamilyInventory(FamilySectionControls section, HardwareFamilyInventory inventory)
    {
        if (inventory.HasWarning)
        {
            section.WarningLabel.Text = "Warning: " + inventory.Warning;
            section.WarningPanel.Visible = true;
        }
        else
        {
            section.WarningLabel.Text = string.Empty;
            section.WarningPanel.Visible = false;
        }

        section.DevicesPanel.SuspendLayout();
        try
        {
            while (section.DevicesPanel.Controls.Count > 0)
            {
                var control = section.DevicesPanel.Controls[0];
                section.DevicesPanel.Controls.RemoveAt(0);
                control.Dispose();
            }

            section.DevicesPanel.RowStyles.Clear();

            if (inventory.Devices.Count == 0)
            {
                section.DevicesPanel.RowCount = 1;
                section.DevicesPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                section.DevicesPanel.Controls.Add(
                    new Label
                    {
                        Text = "No devices detected.",
                        AutoSize = true,
                        ForeColor = SystemColors.GrayText,
                        Margin = new Padding(0, 2, 0, 2),
                    },
                    0,
                    0);
                return;
            }

            section.DevicesPanel.RowCount = inventory.Devices.Count;
            for (var i = 0; i < inventory.Devices.Count; i++)
            {
                var device = inventory.Devices[i];
                section.DevicesPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

                var line = FormatDeviceLine(device);
                var label = new Label
                {
                    Text = line,
                    AutoSize = true,
                    ForeColor = device.IsDisabledByHardware
                        ? SystemColors.Highlight
                        : SystemColors.ControlText,
                    Margin = new Padding(0, 2, 0, 2),
                };

                section.DevicesPanel.Controls.Add(label, 0, i);
            }
        }
        finally
        {
            section.DevicesPanel.ResumeLayout(performLayout: true);
            UiThemeApplier.RefreshDynamicSubtree(section.DevicesPanel);
        }
    }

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

    private void OnFamilyTargetChanged(object? sender, EventArgs e)
    {
        if (suppressControlEvents || sender is not ComboBox combo || combo.Tag is not ConfigDeviceKind family)
        {
            return;
        }

        if (familySections.TryGetValue(family, out var section))
        {
            section.SelectedSelector = (combo.SelectedItem as TargetChoice)?.Selector;
            SetDirty(true);
        }
    }

    private void OnFamilyPersistenceChanged(object? sender, EventArgs e)
    {
        if (suppressControlEvents)
        {
            return;
        }

        UpdateNetworkPersistenceWarning();
        SetDirty(true);
    }

    private void UpdateNetworkPersistenceWarning()
    {
        var hasNetworkPersistence =
            (familySections.TryGetValue(ConfigDeviceKind.Wifi, out var wifi)
                && (wifi.CleanExitCheckBox.Checked || wifi.CrashRebootCheckBox.Checked))
            || (familySections.TryGetValue(ConfigDeviceKind.Ethernet, out var ethernet)
                && (ethernet.CleanExitCheckBox.Checked || ethernet.CrashRebootCheckBox.Checked));

        networkPersistenceBannerPanel.Visible = hasNetworkPersistence;
        UpdateWrapWidths();
    }

    private async void OnRefreshClicked(object? sender, EventArgs e)
    {
        await RefreshAsync();
    }

    private void OnLayoutWidthChanged(object? sender, EventArgs e) => UpdateWrapWidths();

    private void UpdateWrapWidths()
    {
        var bannerWidth = noticeBannerPanel.ClientSize.Width - noticeBannerPanel.Padding.Horizontal;
        if (bannerWidth > 40)
        {
            noticeBannerLabel.MaximumSize = new Size(bannerWidth, 0);
            networkPersistenceBannerLabel.MaximumSize = new Size(bannerWidth, 0);
        }

        var listWidth = scrollPanel.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 32;
        if (listWidth > 80)
        {
            foreach (var section in familySections.Values)
            {
                section.WarningLabel.MaximumSize = new Size(listWidth - 20, 0);
                foreach (Control child in section.DevicesPanel.Controls)
                {
                    if (child is Label deviceLabel)
                    {
                        deviceLabel.MaximumSize = new Size(listWidth, 0);
                    }
                }
            }
        }
    }

    private static string FormatDeviceLine(HardwareDeviceEntry device)
    {
        var baseText = $"{device.Name} — {device.StateLabel}";

        if (!string.IsNullOrWhiteSpace(device.Detail)
            && !device.Name.Contains(device.Detail, StringComparison.OrdinalIgnoreCase))
        {
            baseText += $" ({device.Detail})";
        }

        if (!string.IsNullOrWhiteSpace(device.Id)
            && !string.Equals(device.Id, device.Name, StringComparison.OrdinalIgnoreCase))
        {
            baseText += $" [{device.Id}]";
        }

        return baseText;
    }

    private static string FormatVerifiedStatus(DeviceFamilyStatus status)
    {
        var stateLabel = status.State switch
        {
            VerifiedActionState.On => "On",
            VerifiedActionState.Off => "Off",
            _ => "Unknown",
        };

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(status.LastActionId))
        {
            parts.Add(status.LastActionId);
        }

        if (status.LastStatus is not null)
        {
            parts.Add(status.LastStatus.Value switch
            {
                ActionStatus.Ok => "ok",
                ActionStatus.Partial => "partial",
                _ => "failed",
            });
        }

        if (!string.IsNullOrWhiteSpace(status.VerifiedState))
        {
            parts.Add(status.VerifiedState);
        }

        if (parts.Count == 0 && string.IsNullOrWhiteSpace(status.Message))
        {
            return $"Verified: {stateLabel}";
        }

        var detail = parts.Count > 0 ? string.Join(", ", parts) : string.Empty;
        if (!string.IsNullOrWhiteSpace(status.Message))
        {
            detail = string.IsNullOrEmpty(detail)
                ? status.Message
                : $"{detail} — {status.Message}";
        }

        return $"Verified: {stateLabel} ({detail})";
    }

    private sealed class FamilySectionControls
    {
        public FamilySectionControls(
            TableLayoutPanel container,
            Label verifiedStatusLabel,
            Panel warningPanel,
            Label warningLabel,
            ComboBox targetComboBox,
            CheckBox cleanExitCheckBox,
            CheckBox crashRebootCheckBox,
            TableLayoutPanel devicesPanel)
        {
            Container = container;
            VerifiedStatusLabel = verifiedStatusLabel;
            WarningPanel = warningPanel;
            WarningLabel = warningLabel;
            TargetComboBox = targetComboBox;
            CleanExitCheckBox = cleanExitCheckBox;
            CrashRebootCheckBox = crashRebootCheckBox;
            DevicesPanel = devicesPanel;
        }

        public TableLayoutPanel Container { get; }

        public Label VerifiedStatusLabel { get; }

        public Panel WarningPanel { get; }

        public Label WarningLabel { get; }

        public ComboBox TargetComboBox { get; }

        public CheckBox CleanExitCheckBox { get; }

        public CheckBox CrashRebootCheckBox { get; }

        public TableLayoutPanel DevicesPanel { get; }

        public string? SelectedSelector { get; set; }

        public IReadOnlyList<HardwareDeviceEntry> LatestDevices { get; set; } = Array.Empty<HardwareDeviceEntry>();
    }

    private sealed class TargetChoice
    {
        public static TargetChoice Auto { get; } = new(null, "All matching devices (auto)");

        public TargetChoice(string? selector, string displayText)
        {
            Selector = selector;
            DisplayText = displayText;
        }

        public string? Selector { get; }

        public string DisplayText { get; }

        public override string ToString() => DisplayText;
    }
}
