using DeviceControl.Core.Actions;
using DeviceControl.Core.Hotkeys;
using Xunit;

namespace DeviceControl.Integration.Windows.Acceptance;

/// <summary>
/// M1 exit criterion: a configuration change takes effect through Reload without restarting
/// the app, and a broken configuration keeps the previous bindings active.
/// </summary>
[Collection(AcceptanceCollection.Name)]
public sealed class ConfigReloadAcceptanceTests
{
    [Fact]
    public async Task Reload_SwapsBindingsInPlace_AndKeepsThePreviousOnesWhenTheNewConfigIsInvalid()
    {
        using var workspace = new TempDirectory("reload");
        var configPath = workspace.PathFor("config.json");
        var alphaAction = AcceptanceConfig.LaunchAction("launch.alpha", AcceptanceSupport.WhoamiPath);
        var bravoAction = AcceptanceConfig.LaunchAction("launch.bravo", AcceptanceSupport.WhoamiPath);
        AcceptanceConfig.Write(
            configPath,
            AcceptanceConfig.WithTrigger(alphaAction, "Ctrl+Alt+K"));

        var alphaHandler = new RecordingActionHandler("test-alpha", ActionHandlerResult.Ok("alpha ran"));
        var bravoHandler = new RecordingActionHandler("test-bravo", ActionHandlerResult.Ok("bravo ran"));
        using var harness = AcceptanceHost.Create(
            configPath,
            registry =>
            {
                registry.Register("launch.alpha", alphaHandler);
                registry.Register("launch.bravo", bravoHandler);
            });

        var host = harness.Host;
        var started = host.Start();
        Assert.True(
            started.Success,
            "AppHost.Start() failed for config A: " + AcceptanceSupport.DescribeErrors(started.Errors));
        Assert.Equal(1, started.TriggerCount);
        Assert.Equal("launch.alpha", Assert.Single(harness.Hotkeys.Bindings).ActionId);
        Assert.Equal(
            HotkeyParser.Parse("Ctrl+Alt+K").Canonical,
            Assert.Single(harness.Hotkeys.Bindings).Combo.Canonical);

        // The listener window identifies this running hotkey thread; it must survive Reload().
        var listenerWindow = harness.Hotkeys.WindowHandle;
        Assert.NotEqual(IntPtr.Zero, listenerWindow);

        Assert.True(harness.PressCtrlAlt(SyntheticKeys.VkK, SyntheticKeys.MakeK));
        await harness.WaitForCompletionAsync("launch.alpha");
        Assert.Equal(1, alphaHandler.CallCount);

        // ---- Config B: different trigger, different action -------------------------------
        AcceptanceConfig.Write(configPath, AcceptanceConfig.WithTrigger(bravoAction, "Ctrl+Alt+M"));
        var reload = host.Reload();

        Assert.True(
            reload.Success,
            "Reload() must succeed for config B. Errors: " + AcceptanceSupport.DescribeErrors(reload.Errors));
        Assert.Same(host, harness.Host);
        Assert.Equal(1, reload.TriggerCount);
        Assert.Equal(
            listenerWindow,
            harness.Hotkeys.WindowHandle);

        var bindings = harness.Hotkeys.Bindings;
        Assert.Equal("launch.bravo", Assert.Single(bindings).ActionId);
        Assert.Equal(
            HotkeyParser.Parse("Ctrl+Alt+M").Canonical,
            Assert.Single(bindings).Combo.Canonical);

        var reloadedSnapshot = host.Snapshot();
        Assert.True(reloadedSnapshot.ConfigValid, "config B must be reported as valid.");
        Assert.Equal(1, reloadedSnapshot.TriggerCount);
        Assert.True(reloadedSnapshot.HotkeysRunning, "hotkeys must stay running across Reload().");

        // The old combo is gone, the new one works, and the host was never restarted.
        Assert.False(
            harness.PressCtrlAlt(SyntheticKeys.VkK, SyntheticKeys.MakeK),
            "Ctrl+Alt+K must no longer be bound after reloading to config B.");
        Assert.Equal(1, alphaHandler.CallCount);

        Assert.True(
            harness.PressCtrlAlt(SyntheticKeys.VkM, SyntheticKeys.MakeM),
            "Ctrl+Alt+M must be bound after reloading to config B.");
        await harness.WaitForCompletionAsync("launch.bravo");
        Assert.Equal(1, bravoHandler.CallCount);

        // Start() throws for an already-started host: proof that Reload() did not restart it.
        Assert.Throws<InvalidOperationException>(() => host.Start());

        // ---- Invalid rewrite: keep the previous bindings ---------------------------------
        AcceptanceConfig.WriteRaw(configPath, "{ this is not json }");
        var failedReload = host.Reload();

        Assert.False(
            failedReload.Success,
            "an invalid configuration rewrite must not be reported as a successful reload.");
        Assert.NotEmpty(failedReload.Errors);
        Assert.NotNull(failedReload.Config);
        Assert.Contains(
            "configuration error",
            harness.Notifications.AllText,
            StringComparison.OrdinalIgnoreCase);

        var failedSnapshot = host.Snapshot();
        Assert.False(failedSnapshot.ConfigValid, "the failed reload must be visible in the snapshot.");
        Assert.True(failedSnapshot.HotkeysRunning, "hotkeys must keep running after a failed reload.");
        Assert.Equal(1, failedSnapshot.TriggerCount);
        Assert.True(failedSnapshot.ConfigErrorCount > 0, "the snapshot must report the configuration errors.");

        var surviving = Assert.Single(harness.Hotkeys.Bindings);
        Assert.Equal("launch.bravo", surviving.ActionId);
        Assert.True(
            harness.PressCtrlAlt(SyntheticKeys.VkM, SyntheticKeys.MakeM),
            "the previous binding must still fire after a failed reload.");
        await harness.WaitForCompletionAsync("launch.bravo", expectedCount: 2);
        Assert.Equal(2, bravoHandler.CallCount);
    }
}
