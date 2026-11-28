using DeviceControl.App.Windows.Actions.Launch;
using DeviceControl.App.Windows.Logging;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.Acceptance;

/// <summary>
/// M1 exit criterion: the log shows the real result of every action, with enough context to
/// diagnose it. This uses the same factory and observer AppHost wires at runtime, pointed at
/// a temp log directory so the acceptance run leaves nothing behind.
/// </summary>
[Collection(AcceptanceCollection.Name)]
public sealed class ActionLoggingAcceptanceTests
{
    private static readonly string[] RequiredFieldNames =
    {
        "\"timestamp\":",
        "\"actionId\":",
        "\"trigger\":",
        "\"layer\":",
        "\"durationMs\":",
        "\"result\":",
    };

    [Fact]
    public async Task OkAndFailedActions_AreLoggedWithTimestampActionTriggerLayerDurationAndResult()
    {
        using var workspace = new TempDirectory("logging");
        var logDirectory = workspace.PathFor("logs");
        using var log = LoggingFactory.Create(
            new ConfigLogging { Level = ConfigLogLevel.Info },
            logDirectory);
        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
        {
            RepeatGuardWindow = TimeSpan.Zero,
        });
        using var subscription = dispatcher.Subscribe(new ActionLogObserver(log.Logger));

        var previousRun = DateTimeOffset.UtcNow;

        var okHandler = new LaunchActionHandler(
            AcceptanceSupport.WhoamiPath,
            Array.Empty<string>(),
            new ProcessLauncher());
        var okResult = await dispatcher.EnqueueAsync(Request("launch.whoami", okHandler));
        Assert.Equal(ActionStatus.Ok, okResult.Status);

        var failHandler = new LaunchActionHandler(
            workspace.PathFor("missing.exe"),
            Array.Empty<string>(),
            new ProcessLauncher());
        var failedResult = await dispatcher.EnqueueAsync(Request("launch.missing", failHandler));
        Assert.Equal(ActionStatus.Failed, failedResult.Status);

        Assert.StartsWith(logDirectory, log.FilePath, StringComparison.OrdinalIgnoreCase);

        var lines = ActionLogFile.Read(log.FilePath);
        Assert.Equal(2, lines.Count);

        var okLine = Assert.Single(lines, line => line.ActionId == "launch.whoami");
        Assert.Equal("info", okLine.Level);
        Assert.Equal(ActionLogObserver.EventName, okLine.Event);
        Assert.Equal(AppHost.HotkeyTrigger, okLine.Trigger);
        Assert.Equal(nameof(ActionLayer.UserSession), okLine.Layer);
        Assert.Equal(nameof(ActionStatus.Ok), okLine.Result);
        Assert.True(okLine.DurationMs >= 0, "durationMs must be a non-negative number of milliseconds.");
        Assert.InRange(okLine.Timestamp, previousRun.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        AssertEveryRequiredFieldIsPresent(okLine);

        var failedLine = Assert.Single(lines, line => line.ActionId == "launch.missing");
        Assert.Equal("error", failedLine.Level);
        Assert.Equal(ActionLogObserver.EventName, failedLine.Event);
        Assert.Equal(AppHost.HotkeyTrigger, failedLine.Trigger);
        Assert.Equal(nameof(ActionLayer.UserSession), failedLine.Layer);
        Assert.Equal(nameof(ActionStatus.Failed), failedLine.Result);
        Assert.True(failedLine.DurationMs >= 0, "durationMs must be a non-negative number of milliseconds.");
        Assert.Contains("Executable not found", failedLine.Message!, StringComparison.Ordinal);
        AssertEveryRequiredFieldIsPresent(failedLine);

        AcceptanceSupport.WaitForProcessToExit(
            AcceptanceSupport.ParseVerifiedProcessId(okResult));
    }

    private static void AssertEveryRequiredFieldIsPresent(ActionLogLine line)
    {
        foreach (var field in RequiredFieldNames)
        {
            Assert.True(
                line.Raw.Contains(field, StringComparison.Ordinal),
                $"the action log line must contain {field} but was: {line.Raw}");
        }
    }

    private static ActionRequest Request(string actionId, IActionHandler handler) => new()
    {
        ActionId = actionId,
        DeviceKey = AppHost.DeviceKeyFor(actionId),
        Layer = AppHost.LayerFor(actionId),
        Trigger = AppHost.HotkeyTrigger,
        Handler = handler,
    };
}
