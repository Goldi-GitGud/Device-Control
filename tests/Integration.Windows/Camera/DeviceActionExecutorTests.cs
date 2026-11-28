using DeviceControl.Core.Actions;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Actions.Camera;
using Xunit;
using RecordingLogger = DeviceControl.Integration.Windows.Ipc.RecordingLogger;

namespace DeviceControl.Integration.Windows.Camera;

/// <summary>
/// The service's action registry: which families it owns, what it logs, and how it refuses an
/// id that reached it through a composition error.
/// </summary>
public sealed class DeviceActionExecutorTests
{
    private const string CameraA = @"USB\VID_0001&PID_0001\A";

    private static (DeviceActionExecutor Executor,
        FakeCameraDeviceController Controller,
        RecordingLogger Logger) Create()
    {
        var controller = new FakeCameraDeviceController();
        var logger = new RecordingLogger();
        var handler = new CameraDeviceActionHandler(
            controller,
            new RecordingDeviceRecorder(),
            logger);

        return (new DeviceActionExecutor(handler, logger), controller, logger);
    }

    private static ActionCommand Command(string actionId) =>
        new()
        {
            ActionId = actionId,
            Trigger = "hotkey",
            Caller = "test-caller",
        };

    [Theory]
    [InlineData("camera.off")]
    [InlineData("camera.on")]
    [InlineData("camera.toggle")]
    public void OwnsTheCameraFamily(string actionId)
    {
        var (executor, _, _) = Create();

        Assert.True(executor.CanExecute(actionId));
    }

    [Theory]
    [InlineData("mic.off")]
    [InlineData("bluetooth.off")]
    [InlineData("wifi.off")]
    [InlineData("ethernet.off")]
    [InlineData("panic.all")]
    [InlineData("my.custom")]
    public void DoesNotOwnAnyOtherFamilyYet(string actionId)
    {
        var (executor, _, _) = Create();

        Assert.False(executor.CanExecute(actionId));
    }

    [Fact]
    public async Task AnExecutedAction_IsLoggedWithTheReadback()
    {
        var (executor, controller, logger) = Create();
        controller.Add(CameraA, CameraDeviceState.Enabled);

        var outcome = await executor.ExecuteAsync(Command("camera.off"), CancellationToken.None);

        Assert.Equal(CameraDeviceActionHandler.MechanismName, outcome.Mechanism);
        Assert.Equal(ActionStatus.Ok, outcome.Result.Status);

        var entry = Assert.Single(logger.Entries, item => item.Event == "action.executed");
        Assert.Contains("camera.off", entry.Message);
        Assert.Contains("verified: 1 disabled", entry.Message);
    }

    [Fact]
    public async Task AnActionOutsideTheFamily_IsACompositionError()
    {
        var (executor, controller, _) = Create();

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await executor.ExecuteAsync(Command("mic.off"), CancellationToken.None));

        Assert.Equal(0, controller.EnumerateCalls);
    }
}
