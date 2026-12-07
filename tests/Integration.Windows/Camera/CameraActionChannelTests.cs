using DeviceControl.App.Windows.Actions;
using DeviceControl.App.Windows.Actions.Camera;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Service.Windows.Actions;
using Xunit;
using RecordingLogger = DeviceControl.Integration.Windows.State.RecordingLogger;

namespace DeviceControl.Integration.Windows.Camera;

public sealed class CameraActionChannelTests
{
    private static ActionContext Context(string actionId) => new()
    {
        ActionId = actionId,
        DeviceKey = "camera",
        Layer = ActionLayer.L2Device,
        Trigger = "hotkey",
    };

    private static IpcClient NewClient(RunningIpcServer server) =>
        new(
            new IpcClientOptions
            {
                PipeName = server.PipeName,
                ConnectTimeout = TimeSpan.FromSeconds(2),
                RequestTimeout = TimeSpan.FromSeconds(5),
                RequirePrivilegedServer = false,
            },
            new RecordingLogger());

    private static StubExecutor Stub(
        ActionStatus status = ActionStatus.Ok,
        string? verifiedState = "disabled") =>
        new()
        {
            Handler = (_, _) => ValueTask.FromResult(new ActionCommandOutcome
            {
                Mechanism = "device-disable",
                Result = new ActionHandlerResult
                {
                    Status = status,
                    VerifiedState = verifiedState,
                    Message = "CAMERA off (device-disable): 1 disabled.",
                    Items =
                    [
                        new ActionItemResult
                        {
                            ItemId = @"USB\VID_0001&PID_0001\A",
                            Status = status,
                            PriorState = "enabled",
                            VerifiedState = verifiedState,
                            Message = "disabled",
                        },
                    ],
                },
            }),
        };

    [Fact]
    public async Task Off_ReachesTheServiceAndReturnsTheReadback()
    {
        var executor = Stub();
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);
        var handler = new CameraActionHandler(new IpcActionChannel(client, new RecordingLogger()));

        var result = await handler.ExecuteAsync(Context("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("disabled", result.VerifiedState);
        Assert.Equal("device-disable", handler.Mechanism);

        var command = Assert.Single(executor.Calls);
        Assert.Equal("camera.off", command.ActionId);
        Assert.Equal("hotkey", command.Trigger);

        var item = Assert.Single(result.Items);
        Assert.Equal("disabled", item.VerifiedState);
    }

    [Fact]
    public async Task AnOkAnswerWithoutAReadback_IsTreatedAsAFailure()
    {
        var executor = Stub(verifiedState: null);
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);
        var handler = new CameraActionHandler(new IpcActionChannel(client, new RecordingLogger()));

        var result = await handler.ExecuteAsync(Context("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("without a verified state", result.Message);
    }

    [Fact]
    public async Task ARefusedAction_BecomesAFailedResult()
    {
        // The service does not own the camera family in this build: the router answers
        // Unavailable, which must surface as a failed action, not as a silent no-op.
        var executor = Stub();
        executor.OwnsFamily = false;
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);
        var handler = new CameraActionHandler(new IpcActionChannel(client, new RecordingLogger()));

        var result = await handler.ExecuteAsync(Context("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("refused by the service", result.Message);
        Assert.Empty(executor.Calls);
    }

    [Fact]
    public async Task AnUnreachableService_BecomesAFailedResultThatNamesTheReason()
    {
        // No server on this pipe: the client cannot connect, which is the "service is not
        // installed" case.
        await using var idle = new IpcClient(
            new IpcClientOptions
            {
                PipeName = "DeviceControl.missing." + Guid.NewGuid().ToString("N"),
                ConnectTimeout = TimeSpan.FromMilliseconds(250),
            },
            new RecordingLogger());

        var missing = new CameraActionHandler(new IpcActionChannel(idle, new RecordingLogger()));
        var result = await missing.ExecuteAsync(Context("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("could not reach the service", result.Message);
    }

    [Fact]
    public async Task ANonCameraAction_IsFailedBeforeTheServiceIsCalled()
    {
        var executor = Stub();
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);
        var handler = new CameraActionHandler(new IpcActionChannel(client, new RecordingLogger()));

        var result = await handler.ExecuteAsync(Context("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Empty(executor.Calls);
    }

    [Theory]
    [InlineData("camera.off", "camera", @"USB\VID_046D\CAM_1", true, false)]
    [InlineData("vcam.off", "vcam", @"SWD\DRIVER\OBS_VCAM", false, true)]
    [InlineData("wifi.off", "wifi", "{GUID-WIFI-1}", false, false)]
    [InlineData("ethernet.off", "ethernet", @"PCI\VEN_8086\ETH_1", true, true)]
    public async Task IpcV4_CameraVcamWifiAndEthernetActions_RoundTripWithTargetDeviceAndPersistence(
        string actionId,
        string deviceKey,
        string targetDevice,
        bool persistOnCleanExit,
        bool persistOnReboot)
    {
        var executor = new StubExecutor { OwnsAllSupportedActions = true };
        executor.Handler = (cmd, _) => ValueTask.FromResult(new ActionCommandOutcome
        {
            Mechanism = "device-disable",
            Result = new ActionHandlerResult
            {
                Status = ActionStatus.Ok,
                VerifiedState = "disabled",
                Message = $"{cmd.ActionId} verified disabled.",
                Items =
                [
                    new ActionItemResult
                    {
                        ItemId = cmd.TargetDevice ?? "auto",
                        Status = ActionStatus.Ok,
                        PriorState = "enabled",
                        VerifiedState = "disabled",
                        Message = "disabled",
                    },
                ],
            },
        });

        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);
        var channel = new IpcActionChannel(client, new RecordingLogger());

        var result = await channel.ExecuteAsync(
            actionId,
            "hotkey",
            new IpcActionExecutionOptions
            {
                TargetDevice = targetDevice,
                PersistOnCleanExit = persistOnCleanExit,
                PersistOnReboot = persistOnReboot,
            },
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("disabled", result.VerifiedState);

        var command = Assert.Single(executor.Calls);
        Assert.Equal(actionId, command.ActionId);
        Assert.Equal("hotkey", command.Trigger);
        Assert.Equal(targetDevice, command.TargetDevice);
        Assert.Equal(persistOnCleanExit, command.PersistOnCleanExit);
        Assert.Equal(persistOnReboot, command.PersistOnReboot);
        _ = deviceKey;
    }

    private sealed class StubExecutor : IActionCommandExecutor
    {
        public List<ActionCommand> Calls { get; } = [];

        public bool OwnsFamily { get; set; } = true;

        public bool OwnsAllSupportedActions { get; set; }

        public Func<ActionCommand, CancellationToken, ValueTask<ActionCommandOutcome>>? Handler
        {
            get;
            set;
        }

        public bool CanExecute(string actionId) =>
            OwnsAllSupportedActions || (OwnsFamily && actionId.StartsWith("camera.", StringComparison.Ordinal));

        public ValueTask<ActionCommandOutcome> ExecuteAsync(
            ActionCommand command,
            CancellationToken cancellationToken)
        {
            Calls.Add(command);

            return Handler!(command, cancellationToken);
        }
    }
}
