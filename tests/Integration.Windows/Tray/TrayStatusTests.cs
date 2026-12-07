using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class TrayStatusTests
{
    [Fact]
    public void StatusNamesTheDeviceActionsThisBuildHas()
    {
        var states = new[]
        {
            TrayStatusSnapshot.Empty,
            new TrayStatusSnapshot(true, 0, true, 0),
            new TrayStatusSnapshot(true, 3, true, 0),
            new TrayStatusSnapshot(true, 3, false, 0),
            new TrayStatusSnapshot(false, 0, false, 2),
        };

        foreach (var state in states)
        {
            var text = TrayStatus.Describe(state);
            Assert.Contains(TrayStatus.DeviceActionsNote, text, StringComparison.Ordinal);
            Assert.Contains("mic", text, StringComparison.Ordinal);
            Assert.Contains("camera", text, StringComparison.Ordinal);
            Assert.Contains("Bluetooth", text, StringComparison.Ordinal);
            Assert.Contains("WiFi", text, StringComparison.Ordinal);
            Assert.Contains("Ethernet", text, StringComparison.Ordinal);
            Assert.Contains("Lockdown", text, StringComparison.Ordinal);
            Assert.Contains("Privacy Curtain", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task UnavailableActionHandler_DescribesUnavailableActionCleanly()
    {
        var handler = new UnavailableActionHandler();
        var result = await handler.ExecuteAsync(
            new Core.Actions.ActionContext
            {
                ActionId = "camera.toggle",
                DeviceKey = "camera",
                Layer = Core.Actions.ActionLayer.L2Device,
                Trigger = "ui",
            },
            CancellationToken.None);

        Assert.Equal(Core.Actions.ActionStatus.Failed, result.Status);
        Assert.Equal("Action 'camera.toggle' is not available.", result.Message);
    }

    [Fact]
    public void InvalidConfigIsCalledOutWithTheErrorCount()
    {
        var text = TrayStatus.Describe(new TrayStatusSnapshot(false, 0, false, 4));

        Assert.Contains("Config invalid (4 error(s))", text, StringComparison.Ordinal);
        Assert.Contains("hotkeys stopped", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FailedReloadDoesNotClaimHotkeysAreStopped()
    {
        var text = TrayStatus.Describe(new TrayStatusSnapshot(false, 3, true, 1));

        Assert.Contains("Config reload failed (1 error(s))", text, StringComparison.Ordinal);
        Assert.Contains("previous 3 hotkey(s) still active", text, StringComparison.Ordinal);
        Assert.DoesNotContain("hotkeys stopped", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyConfigAsksForHotkeysInsteadOfPretendingToWork()
    {
        var text = TrayStatus.Describe(new TrayStatusSnapshot(true, 0, true, 0));

        Assert.Contains("No hotkeys configured", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ActiveHotkeysAreCounted()
    {
        var text = TrayStatus.Describe(new TrayStatusSnapshot(true, 2, true, 0));

        Assert.Contains("Hotkeys active (2)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TooltipStaysInsideThePlatformLimit()
    {
        var tooltip = TrayStatus.Tooltip(new TrayStatusSnapshot(false, 0, false, 99));

        Assert.True(tooltip.Length <= TrayStatus.TooltipMaxLength, tooltip);
    }

    [Fact]
    public void Describe_AppendsVerifiedDeviceStatusSummaryWithSingleTrailingPeriod()
    {
        var withSummary = TrayStatus.Describe(
            new TrayStatusSnapshot(true, 2, true, 0, DeviceStatusSummary: "Off: Mic, Cam"));
        Assert.EndsWith("Off: Mic, Cam.", withSummary, StringComparison.Ordinal);

        var alreadyTerminated = TrayStatus.Describe(
            new TrayStatusSnapshot(true, 2, true, 0, DeviceStatusSummary: "Devices: none off."));
        Assert.EndsWith("Devices: none off.", alreadyTerminated, StringComparison.Ordinal);
        Assert.DoesNotContain("..", alreadyTerminated, StringComparison.Ordinal);
    }

    [Fact]
    public void Tooltip_SurfacesDeviceStatusWhenHealthyWithinPlatformLimit()
    {
        var tooltip = TrayStatus.Tooltip(new TrayStatusSnapshot(
            ConfigValid: true,
            TriggerCount: 4,
            HotkeysRunning: true,
            ConfigErrorCount: 0,
            DeviceStatusSummary: "Off: Mic, Cam, BT, WiFi, Eth"));

        Assert.Equal("Hotkeys (4) | Off: Mic, Cam, BT, WiFi, Eth", tooltip);
        Assert.True(tooltip.Length <= TrayStatus.TooltipMaxLength, tooltip);

        var longTooltip = TrayStatus.Tooltip(new TrayStatusSnapshot(
            ConfigValid: true,
            TriggerCount: 12,
            HotkeysRunning: true,
            ConfigErrorCount: 0,
            DeviceStatusSummary: "Off: Mic, Cam, BT, WiFi, Eth | Failed: something-really-long-here"));

        Assert.True(longTooltip.Length <= TrayStatus.TooltipMaxLength, longTooltip);
        Assert.StartsWith("Hotkeys (12) | Off:", longTooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void Tooltip_KeepsConfigErrorsAndWarningsProminentOverDeviceSummary()
    {
        var invalidTooltip = TrayStatus.Tooltip(new TrayStatusSnapshot(
            ConfigValid: false,
            TriggerCount: 0,
            HotkeysRunning: false,
            ConfigErrorCount: 3,
            DeviceStatusSummary: "Off: Mic"));

        Assert.StartsWith("Config invalid (3 error(s))", invalidTooltip, StringComparison.Ordinal);

        var warningTooltip = TrayStatus.Tooltip(new TrayStatusSnapshot(
            ConfigValid: true,
            TriggerCount: 2,
            HotkeysRunning: true,
            ConfigErrorCount: 0,
            HotkeyWarningCount: 1,
            DeviceStatusSummary: "Off: Mic"));

        Assert.Contains("1 hotkey warning(s)", warningTooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void PortableMode_UsesPortableDescriptionAndTooltipPrefix()
    {
        var snapshot = new TrayStatusSnapshot(
            ConfigValid: true,
            TriggerCount: 3,
            HotkeysRunning: true,
            ConfigErrorCount: 0,
            DeviceStatusSummary: "Off: Mic",
            IsPortableMode: true);

        var description = TrayStatus.Describe(snapshot);
        var tooltip = TrayStatus.Tooltip(snapshot);

        Assert.Contains(TrayStatus.PortableActionsNote, description, StringComparison.Ordinal);
        Assert.DoesNotContain(TrayStatus.DeviceActionsNote, description, StringComparison.Ordinal);
        Assert.True(tooltip.Length <= TrayStatus.TooltipMaxLength, tooltip);
        Assert.StartsWith("Portable | Hotkeys (3) | Off: Mic", tooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void PersistedFamilies_SurfaceBadgeStatusAndCutIconState()
    {
        var snapshot = new TrayStatusSnapshot(
            ConfigValid: true,
            TriggerCount: 2,
            HotkeysRunning: true,
            ConfigErrorCount: 0,
            PersistedFamilies: new[] { "mic", "camera" });

        var description = TrayStatus.Describe(snapshot);
        var tooltip = TrayStatus.Tooltip(snapshot);

        Assert.Contains("Persisted OFF: Microphone, Camera", description, StringComparison.Ordinal);
        Assert.Contains("End Lockdown / Restore all", description, StringComparison.Ordinal);
        Assert.Equal("Persisted OFF: Microphone, Camera", tooltip);
        Assert.True(AppIcons.HasActiveCut(
            DeviceControl.Core.Status.ActionStatusSnapshot.Empty,
            privacyCurtainActive: false,
            hasPersistedOff: true));
    }

    [Fact]
    public void Tooltip_CombinesActiveDeviceSummaryWithPersistedFamiliesWithinLimit()
    {
        var activeAndPersisted = TrayStatus.Tooltip(new TrayStatusSnapshot(
            ConfigValid: true,
            TriggerCount: 4,
            HotkeysRunning: true,
            ConfigErrorCount: 0,
            DeviceStatusSummary: "Off: Mic, Cam",
            PersistedFamilies: new[] { "mic" }));

        Assert.Equal("Off: Mic, Cam | Stay off: Mic", activeAndPersisted);
        Assert.True(activeAndPersisted.Length <= TrayStatus.TooltipMaxLength, activeAndPersisted);

        var noneOffWithPersisted = TrayStatus.Tooltip(new TrayStatusSnapshot(
            ConfigValid: true,
            TriggerCount: 4,
            HotkeysRunning: true,
            ConfigErrorCount: 0,
            DeviceStatusSummary: "Devices: none off",
            PersistedFamilies: new[] { "mic" }));

        Assert.Equal("Persisted OFF: Microphone", noneOffWithPersisted);

        var portableCombined = TrayStatus.Tooltip(new TrayStatusSnapshot(
            ConfigValid: true,
            TriggerCount: 2,
            HotkeysRunning: true,
            ConfigErrorCount: 0,
            DeviceStatusSummary: "Off: Mic, Cam",
            IsPortableMode: true,
            PersistedFamilies: new[] { "mic" }));

        Assert.Equal("Portable | Off: Mic, Cam | Stay off: Mic", portableCombined);
        Assert.True(portableCombined.Length <= TrayStatus.TooltipMaxLength, portableCombined);
    }
}
