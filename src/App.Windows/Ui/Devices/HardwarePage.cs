using System.Globalization;
using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui.Devices;

public sealed partial class HardwarePage : SettingsPageBase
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
        try
        {
            await RefreshAsync();
        }
        catch (Exception)
        {
        }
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
