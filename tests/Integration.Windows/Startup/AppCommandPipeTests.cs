using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using Xunit;

namespace DeviceControl.Integration.Windows.Startup;

public sealed class AppCommandPipeTests
{
    [Theory]
    [InlineData("--run", "mic.toggle", "mic.toggle")]
    [InlineData("--RUN", "profile.meeting", "profile.meeting")]
    public void CommandLineOptions_ParsesRunFlag(string flag, string value, string expected)
    {
        var options = CommandLineOptions.Parse([flag, value]);

        Assert.True(options.HasRunAction);
        Assert.Equal(expected, options.RunActionId);
        Assert.Null(options.Error);
    }

    [Fact]
    public void CommandLineOptions_ParsesRunEqualsSyntax()
    {
        var options = CommandLineOptions.Parse(["--run=camera.off"]);

        Assert.True(options.HasRunAction);
        Assert.Equal("camera.off", options.RunActionId);
        Assert.Null(options.Error);
    }

    [Theory]
    [InlineData("--run")]
    [InlineData("--run=")]
    public void CommandLineOptions_MissingRunValueSetsError(string flag)
    {
        var options = CommandLineOptions.Parse([flag]);

        Assert.False(options.HasRunAction);
        Assert.NotNull(options.Error);
    }

    [Fact]
    public void CommandLineOptions_RestoreAndShutdownTakePrecedenceOverRun()
    {
        var restoreFirst = CommandLineOptions.Parse(["--run", "mic.off", "--restore"]);
        Assert.True(restoreFirst.RestoreRequested);
        Assert.False(restoreFirst.HasRunAction);

        var shutdownFirst = CommandLineOptions.Parse(["--run=mic.off", "--shutdown"]);
        Assert.True(shutdownFirst.ShutdownRequested);
        Assert.False(shutdownFirst.HasRunAction);
    }

    [Fact]
    public async Task PipeServer_ExecutesActionAndMapsOkAndFailedExitCodes()
    {
        var pipeName = "DeviceControl.test.cmd." + Guid.NewGuid().ToString("N");
        using var server = new AppCommandPipe.Server(
            pipeName,
            (actionId, _) => Task.FromResult(new ActionResult
            {
                ActionId = actionId,
                DeviceKey = actionId,
                Layer = ActionLayer.UserSession,
                Status = actionId == "mic.toggle" ? ActionStatus.Ok : ActionStatus.Failed,
                Mechanism = "test",
                Message = actionId == "mic.toggle" ? "Muted" : "Not configured",
                Duration = TimeSpan.Zero,
            }));

        var okOutcome = await AppCommandPipe.SendAsync(pipeName, "mic.toggle", TimeSpan.FromSeconds(5));
        Assert.Equal(0, okOutcome.ExitCode);
        Assert.Equal("Muted", okOutcome.Message);

        var failOutcome = await AppCommandPipe.SendAsync(pipeName, "unknown.action", TimeSpan.FromSeconds(5));
        Assert.Equal(1, failOutcome.ExitCode);
        Assert.Equal("Not configured", failOutcome.Message);
    }

    [Fact]
    public async Task PipeClient_RejectsControlCharsAndReportsMissingServerAsExitTwo()
    {
        var invalid = await AppCommandPipe.SendAsync("unused-pipe", "mic.off\nbad", TimeSpan.FromSeconds(1));
        Assert.Equal(1, invalid.ExitCode);

        var absentPipe = "DeviceControl.test.absent.cmd." + Guid.NewGuid().ToString("N");
        var missing = await AppCommandPipe.SendAsync(absentPipe, "mic.toggle", TimeSpan.FromMilliseconds(250));
        Assert.Equal(2, missing.ExitCode);
    }
}
