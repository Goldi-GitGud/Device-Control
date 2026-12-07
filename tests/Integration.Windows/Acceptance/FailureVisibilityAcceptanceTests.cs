using DeviceControl.App.Windows.Logging;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Logging;
using Xunit;

namespace DeviceControl.Integration.Windows.Acceptance;

[Collection(AcceptanceCollection.Name)]
public sealed class FailureVisibilityAcceptanceTests
{
    [Fact]
    public async Task HotkeyBoundToAnActionWithoutAHandler_FailsVisiblyAndLogsAtErrorLevel()
    {
        using var workspace = new TempDirectory("unavailable");
        var configPath = workspace.PathFor("config.json");
        AcceptanceConfig.Write(
            configPath,
            AcceptanceConfig.WithTrigger(
                AcceptanceConfig.LaunchAction("launch.ghost", AcceptanceSupport.WhoamiPath),
                "Ctrl+Alt+K"));

        // No handler is registered for launch.ghost on purpose: the host must use its
        // UnavailableActionHandler fallback rather than doing nothing or faking success.
        using var harness = AcceptanceHost.Create(configPath);
        var logPath = Path.Combine(workspace.PathFor("logs"), LoggingFactory.PerProcessFileName());

        var started = harness.Host.Start();
        Assert.True(
            started.Success,
            "AppHost.Start() failed: " + AcceptanceSupport.DescribeErrors(started.Errors));
        var logOffset = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;

        var fired = harness.PressCtrlAlt(SyntheticKeys.VkK, SyntheticKeys.MakeK);
        Assert.True(fired, "Ctrl+Alt+K must be bound to launch.ghost, so the provider must fire.");

        var completed = await harness.WaitForCompletionAsync("launch.ghost");
        var result = completed.Result;

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal("not-implemented", result.Mechanism);
        Assert.Null(result.VerifiedState);
        Assert.Equal(AppHost.HotkeyTrigger, completed.Trigger);
        Assert.Equal(ActionLayer.UserSession, completed.Layer);
        Assert.NotNull(result.Message);
        Assert.Contains(
            "is not available.",
            result.Message!,
            StringComparison.Ordinal);

        // The user must see the failure, not a silent no-op or a success balloon.
        Assert.Contains(
            harness.Notifications.Messages,
            message => message.Message.Contains(
                "is not available.",
                StringComparison.Ordinal));

        // The product log (AppHost writes to the configured logDirectory) must carry an error line.
        var logLine = await ActionLogFile.WaitForActionAsync(logPath, logOffset, "launch.ghost");
        Assert.Equal("error", logLine.Level);
        Assert.Equal(nameof(ActionStatus.Failed), logLine.Result);
        Assert.Equal(AppHost.HotkeyTrigger, logLine.Trigger);
        Assert.Equal(nameof(ActionLayer.UserSession), logLine.Layer);
        Assert.NotNull(logLine.Message);
        Assert.Contains(
            "is not available.",
            logLine.Message!,
            StringComparison.Ordinal);
        Assert.Equal(ActionLogObserver.EventName, logLine.Event);
    }
}
