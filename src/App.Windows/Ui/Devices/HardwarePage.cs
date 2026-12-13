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
    private readonly StackPanel familiesStack;
    private readonly Dictionary<ConfigDeviceKind, FamilySectionControls> familySections;
    private readonly UiFactory.RefreshGate refreshGate = new();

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
        refreshGate.Cancel();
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

        var (localCts, _, generation) = refreshGate.Begin();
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

            foreach (var section in familySections.Values)
            {
                section.TargetComboBox.SelectedIndexChanged -= OnFamilyTargetChanged;
                section.CleanExitCheckBox.CheckedChanged -= OnFamilyPersistenceChanged;
                section.CrashRebootCheckBox.CheckedChanged -= OnFamilyPersistenceChanged;
            }

            refreshGate.Dispose();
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
            if (generation == refreshGate.CurrentGeneration && !IsDisposed && !Disposing && !disposed)
            {
                PostToUi(() =>
                {
                    if (generation == refreshGate.CurrentGeneration && !IsDisposed && !Disposing && !disposed)
                    {
                        isRefreshing = false;
                    }
                }, () => disposed);
            }

            refreshGate.Release(localCts);
        }
    }

    private bool IsInvalidated(CancellationTokenSource localCts, long generation) =>
        disposed || IsDisposed || Disposing || refreshGate.IsInvalidated(localCts, generation);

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

        var isSubsequentProbe = hasCompletedProbe;
        hasCompletedProbe = true;
        isRefreshing = false;

        var probedTime = snapshot.ProbedAt == DateTimeOffset.MinValue
            ? "completed"
            : snapshot.ProbedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        probeStatusLabel.Text = $"Last scanned: {probedTime}";

        var changedDevicesPanels = new List<StackPanel>();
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
                if (isSubsequentProbe
                    && string.Equals(section.LastWarning, inventory.Warning, StringComparison.Ordinal)
                    && DevicesMatch(section.LatestDevices, inventory.Devices))
                {
                    continue;
                }

                section.LatestDevices = inventory.Devices;
                section.LastWarning = inventory.Warning;
                RenderFamilyInventory(section, inventory);
                changedDevicesPanels.Add(section.DevicesPanel);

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
        }
        finally
        {
            familiesStack.ResumeLayout(performLayout: false);
        }

        foreach (var devicesPanel in changedDevicesPanels)
        {
            UiThemeApplier.RefreshDynamicSubtree(devicesPanel, performLayout: false);
        }

        if (changedDevicesPanels.Count > 0)
        {
            UiFactory.PerformLayoutRecursive(familiesStack);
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

            if (inventory.Devices.Count == 0)
            {
                section.DevicesPanel.Controls.Add(
                    UiFactory.Label(
                        "No devices detected.",
                        foreColor: SystemColors.GrayText,
                        margin: new Padding(0, 2, 0, 2)));
                return;
            }

            for (var i = 0; i < inventory.Devices.Count; i++)
            {
                var device = inventory.Devices[i];
                var label = UiFactory.Label(
                    FormatDeviceLine(device),
                    foreColor: device.IsDisabledByHardware ? SystemColors.Highlight : SystemColors.ControlText,
                    margin: new Padding(0, 2, 0, 2));

                section.DevicesPanel.Controls.Add(label);
            }
        }
        finally
        {
            section.DevicesPanel.ResumeLayout(performLayout: false);
        }
    }

    private static bool DevicesMatch(
        IReadOnlyList<HardwareDeviceEntry> current,
        IReadOnlyList<HardwareDeviceEntry> next)
    {
        if (current.Count != next.Count)
        {
            return false;
        }

        for (var i = 0; i < current.Count; i++)
        {
            var a = current[i];
            var b = next[i];
            if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal)
                || !string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                || !string.Equals(a.StateLabel, b.StateLabel, StringComparison.Ordinal)
                || !string.Equals(a.Detail, b.Detail, StringComparison.Ordinal)
                || a.IsDisabledByHardware != b.IsDisabledByHardware)
            {
                return false;
            }
        }

        return true;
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

        if (networkPersistenceBannerPanel.Visible != hasNetworkPersistence)
        {
            networkPersistenceBannerPanel.Visible = hasNetworkPersistence;
            networkPersistenceBannerPanel.Parent?.PerformLayout();
        }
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
            StackPanel container,
            Label verifiedStatusLabel,
            Panel warningPanel,
            Label warningLabel,
            ComboBox targetComboBox,
            CheckBox cleanExitCheckBox,
            CheckBox crashRebootCheckBox,
            StackPanel devicesPanel)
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

        public StackPanel Container { get; }

        public Label VerifiedStatusLabel { get; }

        public Panel WarningPanel { get; }

        public Label WarningLabel { get; }

        public ComboBox TargetComboBox { get; }

        public CheckBox CleanExitCheckBox { get; }

        public CheckBox CrashRebootCheckBox { get; }

        public StackPanel DevicesPanel { get; }

        public string? SelectedSelector { get; set; }

        public string? LastWarning { get; set; }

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
