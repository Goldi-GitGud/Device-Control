using DeviceControl.App.Windows.Actions.Launch;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Hotkeys;
using Xunit;

namespace DeviceControl.Integration.Windows.Acceptance;

/// <summary>
/// M1 exit criterion: one bound hotkey launches an application, proven end to end
/// (raw input provider -> AppHost dispatch -> real launch handler) without synthetic
/// system keystrokes.
/// </summary>
[Collection(AcceptanceCollection.Name)]
public sealed class HotkeyLaunchAcceptanceTests
{
    [Fact]
    public async Task BoundHotkey_LaunchesWhoami_AndCompletesWithAVerifiedProcessId()
    {
        using var workspace = new TempDirectory("launch");
        var configPath = workspace.PathFor("config.json");
        AcceptanceConfig.Write(
            configPath,
            AcceptanceConfig.WithTrigger(
                AcceptanceConfig.LaunchAction("launch.whoami", AcceptanceSupport.WhoamiPath),
                "Ctrl+Alt+K"));

        using var harness = AcceptanceHost.Create(
            configPath,
            registry => registry.Register(
                "launch.whoami",
                new LaunchActionHandler(
                    AcceptanceSupport.WhoamiPath,
                    Array.Empty<string>(),
                    new ProcessLauncher())));

        var started = harness.Host.Start();
        Assert.True(
            started.Success,
            "AppHost.Start() failed: " + AcceptanceSupport.DescribeErrors(started.Errors));
        Assert.True(
            harness.Host.Handlers.TryResolve("launch.whoami", out var registered)
            && registered is LaunchActionHandler,
            "the real LaunchActionHandler must be the handler for 'launch.whoami'.");

        var fired = harness.PressCtrlAlt(SyntheticKeys.VkK, SyntheticKeys.MakeK);
        Assert.True(
            fired,
            "feeding a synthesized Ctrl+Alt+K key-down through ProcessRawInputBuffer must fire the binding.");

        var completed = await harness.WaitForCompletionAsync("launch.whoami");
        var result = completed.Result;

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(LaunchActionHandler.MechanismName, result.Mechanism);
        Assert.Equal(AppHost.HotkeyTrigger, completed.Trigger);
        Assert.Equal(ActionLayer.UserSession, completed.Layer);
        Assert.Equal(
            HotkeyParser.Parse("Ctrl+Alt+K"),
            Assert.Single(harness.PressedCombos));

        var processId = AcceptanceSupport.ParseVerifiedProcessId(result);
        Assert.Contains("(whoami.exe)", result.VerifiedState!, StringComparison.Ordinal);

        // The launched process must finish and be gone; nothing may be left running.
        AcceptanceSupport.WaitForProcessToExit(processId);
        Assert.True(
            processId != Environment.ProcessId,
            "the verified pid must belong to the launched application, not the test host.");
    }
}
