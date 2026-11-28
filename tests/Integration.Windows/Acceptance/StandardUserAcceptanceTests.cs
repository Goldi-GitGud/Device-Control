using System.Security.Principal;
using DeviceControl.App.Windows.Startup;
using Xunit;

namespace DeviceControl.Integration.Windows.Acceptance;

/// <summary>
/// M1 exit criterion: the app runs as a standard user, with no admin rights and no service.
/// </summary>
[Collection(AcceptanceCollection.Name)]
public sealed class StandardUserAcceptanceTests
{
    [Fact]
    public void HostStartsAsAStandardUserWithoutElevation()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);

        Assert.False(
            principal.IsInRole(WindowsBuiltInRole.Administrator),
            "This process is elevated. M1 acceptance must run as a standard user, otherwise "
            + "'no admin required' is not proven. Re-run the test session from a normal (non-elevated) shell.");

        using var workspace = new TempDirectory("standard-user");
        var configPath = workspace.PathFor("config.json");
        AcceptanceConfig.Write(
            configPath,
            AcceptanceConfig.WithTrigger(
                AcceptanceConfig.LaunchAction("launch.whoami", AcceptanceSupport.WhoamiPath),
                "Ctrl+Alt+K"));

        using var harness = AcceptanceHost.Create(configPath);
        var started = harness.Host.Start();

        Assert.True(
            started.Success,
            "AppHost.Start() must succeed for a standard user with no service. Errors: "
            + AcceptanceSupport.DescribeErrors(started.Errors));
        Assert.True(
            harness.Hotkeys.IsRunning,
            "the raw input hotkey listener must be running after Start(); no elevation is involved.");
        Assert.Single(harness.Hotkeys.Bindings);

        var snapshot = harness.Host.Snapshot();
        Assert.True(snapshot.ConfigValid, "the temp configuration must validate.");
        Assert.True(snapshot.HotkeysRunning, "the tray snapshot must report running hotkeys.");
        Assert.Equal(1, snapshot.TriggerCount);
        Assert.Equal(0, snapshot.ConfigErrorCount);
    }
}
