using System.Windows.Forms;
using DeviceControl.App.Windows.Actions;
using DeviceControl.App.Windows.Actions.Bluetooth;
using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using DeviceControl.App.Windows.Ui.FirstRun;
using DeviceControl.App.Windows.Ui.Status;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using DeviceControl.Integration.Windows.Tray;
using DeviceControl.Integration.Windows.Ui;
using DeviceControl.Integration.Windows.Ui.FirstRun;
using Xunit;

namespace DeviceControl.Integration.Windows.Startup;

public sealed class PortableModeTests
{
    [Fact]
    public void AppPaths_HasPortableMarker_DetectsMarkerFileInDirectory()
    {
        using var tempDir = new TempUiDirectory("portable-marker");

        Assert.False(AppPaths.HasPortableMarker(string.Empty));
        Assert.False(AppPaths.HasPortableMarker("   "));
        Assert.False(AppPaths.HasPortableMarker(tempDir.Root));

        File.WriteAllText(tempDir.PathFor(AppPaths.PortableMarkerFileName), string.Empty);

        Assert.True(AppPaths.HasPortableMarker(tempDir.Root));
    }

    [Fact]
    public void AppPaths_ResolvePortablePaths_PlacesAllStateUnderDataSubdirectory()
    {
        using var tempDir = new TempUiDirectory("portable-paths");
        var expectedDataRoot = Path.GetFullPath(Path.Combine(tempDir.Root, AppPaths.PortableDataFolderName));

        var resolved = AppPaths.ResolvePortablePaths(tempDir.Root + Path.DirectorySeparatorChar);

        Assert.Equal(expectedDataRoot, resolved.RootDirectory);
        Assert.Equal(expectedDataRoot, resolved.ConfigDirectory);
        Assert.Equal(Path.Combine(expectedDataRoot, AppPaths.DefaultConfigFileName), resolved.DefaultConfigPath);
        Assert.Equal(Path.Combine(expectedDataRoot, AppPaths.DefaultThemeFileName), resolved.DefaultThemePath);
        Assert.Equal(Path.Combine(expectedDataRoot, AppPaths.DefaultObsSettingsFileName), resolved.DefaultObsSettingsPath);
        Assert.Equal(Path.Combine(expectedDataRoot, AppPaths.LogFolderName), resolved.LogDirectory);
    }

    [Theory]
    [InlineData("camera.off", "Camera control")]
    [InlineData("wifi.off", "WiFi control")]
    [InlineData("ethernet.off", "Ethernet control")]
    public async Task AppHost_PortableMode_FailsServiceActionsImmediatelyWithHelpfulMessage(
        string actionId,
        string expectedTargetLabel)
    {
        using var tempDir = new TempUiDirectory("portable-service-required");
        var configPath = tempDir.PathFor("config.json");
        File.WriteAllText(configPath, EmptyConfigJson());

        var hotkeys = new FakeHotkeyProvider();
        var notifications = new RecordingNotificationSink();
        using var host = new AppHost(
            configPath,
            hotkeys,
            new ActionDispatcher(),
            notifications,
            enableRecovery: false,
            portableMode: true);

        var start = host.Start();
        Assert.True(start.Success);
        Assert.True(host.IsPortableMode);
        Assert.True(host.Snapshot().IsPortableMode);

        var result = await host.RunActionAsync(actionId, "ui");

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(PortableServiceRequiredHandler.MechanismName, result.Mechanism);
        Assert.Contains(expectedTargetLabel, result.Message, StringComparison.Ordinal);
        Assert.Contains("Windows service", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("portable mode", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AppHost_PortableMode_RestoreAllRestoresLocallyCutMicAndBluetooth()
    {
        using var tempDir = new TempUiDirectory("portable-restore");
        var configPath = tempDir.PathFor("config.json");
        File.WriteAllText(configPath, EmptyConfigJson());

        var micOff = new RecordingActionHandler(ActionHandlerResult.Ok("muted"));
        var micOn = new RecordingActionHandler(ActionHandlerResult.Ok("unmuted"));
        var bluetoothOff = new RecordingActionHandler(ActionHandlerResult.Ok("off"));
        var bluetoothOn = new RecordingActionHandler(ActionHandlerResult.Ok("on"));

        var hotkeys = new FakeHotkeyProvider();
        var notifications = new RecordingNotificationSink();
        using var host = new AppHost(
            configPath,
            hotkeys,
            new ActionDispatcher(),
            notifications,
            enableRecovery: false,
            portableMode: true);
        host.RegisterHandlers(registry =>
        {
            registry.Register(MicActionHandler.OffActionId, micOff);
            registry.Register(MicActionHandler.OnActionId, micOn);
            registry.Register(BluetoothActionHandler.OffActionId, bluetoothOff);
            registry.Register(BluetoothActionHandler.OnActionId, bluetoothOn);
        });

        Assert.True(host.Start().Success);

        Assert.Equal(ActionStatus.Ok, (await host.RunActionAsync(MicActionHandler.OffActionId, "ui")).Status);
        Assert.Equal(ActionStatus.Ok, (await host.RunActionAsync(BluetoothActionHandler.OffActionId, "ui")).Status);

        Assert.Equal(VerifiedActionState.Off, host.StatusTracker.GetFamily(ConfigDeviceKind.Microphone).State);
        Assert.Equal(VerifiedActionState.Off, host.StatusTracker.GetFamily(ConfigDeviceKind.Bluetooth).State);

        var outcome = await host.RestoreAllAsync(CancellationToken.None);

        Assert.True(outcome.Answered);
        Assert.True(outcome.CompletedFully);
        Assert.Equal(2, outcome.Restored);
        Assert.Equal(0, outcome.Failed);
        Assert.Equal(1, micOn.CallCount);
        Assert.Equal(1, bluetoothOn.CallCount);
        Assert.Equal("restore", micOn.LastContext?.Trigger);
        Assert.Equal("restore", bluetoothOn.LastContext?.Trigger);
        Assert.Equal(VerifiedActionState.On, host.StatusTracker.GetFamily(ConfigDeviceKind.Microphone).State);
        Assert.Equal(VerifiedActionState.On, host.StatusTracker.GetFamily(ConfigDeviceKind.Bluetooth).State);
    }

    [Fact]
    public async Task AppHost_PortableMode_RestoreAllWhenNothingCut_CompletesWithZeroChanges()
    {
        using var tempDir = new TempUiDirectory("portable-restore-clean");
        var configPath = tempDir.PathFor("config.json");
        File.WriteAllText(configPath, EmptyConfigJson());

        using var host = new AppHost(
            configPath,
            new FakeHotkeyProvider(),
            new ActionDispatcher(),
            new RecordingNotificationSink(),
            enableRecovery: false,
            portableMode: true);

        Assert.True(host.Start().Success);

        var outcome = await host.RestoreAllAsync(CancellationToken.None);

        Assert.True(outcome.Answered);
        Assert.True(outcome.CompletedFully);
        Assert.Equal(0, outcome.Restored);
    }

    [Fact]
    public async Task AppHost_PortableMode_ShutdownRestoresLocallyCutMicAndBluetooth()
    {
        using var tempDir = new TempUiDirectory("portable-shutdown");
        var configPath = tempDir.PathFor("config.json");
        File.WriteAllText(configPath, EmptyConfigJson());

        var micOff = new RecordingActionHandler(ActionHandlerResult.Ok("muted"));
        var micOn = new RecordingActionHandler(ActionHandlerResult.Ok("unmuted"));
        var bluetoothOff = new RecordingActionHandler(ActionHandlerResult.Ok("off"));
        var bluetoothOn = new RecordingActionHandler(ActionHandlerResult.Ok("on"));

        var host = new AppHost(
            configPath,
            new FakeHotkeyProvider(),
            new ActionDispatcher(),
            new RecordingNotificationSink(),
            enableRecovery: false,
            portableMode: true);
        host.RegisterHandlers(registry =>
        {
            registry.Register(MicActionHandler.OffActionId, micOff);
            registry.Register(MicActionHandler.OnActionId, micOn);
            registry.Register(BluetoothActionHandler.OffActionId, bluetoothOff);
            registry.Register(BluetoothActionHandler.OnActionId, bluetoothOn);
        });

        try
        {
            Assert.True(host.Start().Success);

            Assert.Equal(ActionStatus.Ok, (await host.RunActionAsync(MicActionHandler.OffActionId, "ui")).Status);
            Assert.Equal(ActionStatus.Ok, (await host.RunActionAsync(BluetoothActionHandler.OffActionId, "ui")).Status);

            host.Shutdown();

            Assert.Equal(1, micOn.CallCount);
            Assert.Equal(1, bluetoothOn.CallCount);
            Assert.Equal("recovery", micOn.LastContext?.Trigger);
            Assert.Equal("recovery", bluetoothOn.LastContext?.Trigger);
        }
        finally
        {
            host.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsPages_ShowPortableBannerAndDisableAutostartOnlyInPortableMode(bool isPortableMode)
    {
        StaTestRunner.Run(() =>
        {
            var services = new FakeSettingsHostServices { IsPortableMode = isPortableMode };
            var probe = new StubStatusProbe(new ServiceStatusSnapshot
            {
                State = ServiceInstallState.NotInstalled,
                CanControl = false,
                ScriptsStaged = false,
                TrustedScriptsDirectory = @"C:\Program Files\DeviceControl\install",
                Detail = "Not installed.",
            });

            using var dashboard = new StatusDashboardPage(services);
            using var servicePage = new ServiceSetupPage(
                services,
                statusProbe: probe,
                securityChecker: new ServiceScriptValidatorTests.StubPathSecurityChecker(true),
                trustedScriptsDirectory: @"C:\Program Files\DeviceControl\install",
                confirmUninstall: (_, _) => true,
                copyToClipboard: _ => { });

            var dashboardBanner = FindControl<Label>(dashboard, c => c.Name == "portableModeBanner");
            var serviceBanner = FindControl<Label>(servicePage, c => c.Name == "portableModeBanner");
            var autostartBox = FindControl<CheckBox>(
                servicePage,
                c => c.AccessibleName == "Start Device Control automatically when I sign in");

            Assert.NotNull(dashboardBanner);
            Assert.NotNull(serviceBanner);
            Assert.NotNull(autostartBox);

            Assert.Equal(isPortableMode, dashboardBanner!.Visible);
            Assert.Equal(isPortableMode, serviceBanner!.Visible);
            Assert.Equal(!isPortableMode, autostartBox!.Enabled);
        });
    }

    private static string EmptyConfigJson() =>
        "{\"schemaVersion\":1,\"settings\":{\"logging\":{\"level\":\"info\"},\"autostart\":false},\"actions\":[],\"triggers\":[]}";

    private static T? FindControl<T>(Control root, Predicate<T> predicate)
        where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T typed && predicate(typed))
            {
                return typed;
            }

            var nested = FindControl(child, predicate);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private sealed class StubStatusProbe(ServiceStatusSnapshot snapshot) : IServiceStatusProbe
    {
        public ServiceStatusSnapshot Probe() => snapshot;
    }
}
