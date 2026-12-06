using DeviceControl.App.Windows.Actions;
using DeviceControl.App.Windows.Actions.Camera;
using DeviceControl.App.Windows.Actions.Obs;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Integration.Windows.Camera;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Actions.Camera;
using DeviceControl.Service.Windows.State;
using Xunit;
using RecordingLogger = DeviceControl.Integration.Windows.Ipc.RecordingLogger;

namespace DeviceControl.Integration.Windows.Actions;

public sealed class VirtualCameraActionHandlerTests
{
    private const string PhysicalCam = @"USB\VID_046D&PID_085E\PHYSICAL";
    private const string VirtualCam = @"ROOT\MEDIA\OBS_VIRTUAL_CAM";

    [Fact]
    public async Task VcamOff_StopsActiveObsVirtualCam_AndRestoresOnSessionCleanup()
    {
        var obsClient = new FakeObsVirtualCamClient { VirtualCamActive = true };
        var channel = new FakeServiceChannel((_, _, _) =>
            ValueTask.FromResult(ActionHandlerResult.Ok("none", "no PnP drivers")));

        using var tempDir = new TempTestDir();
        var obsPath = Path.Combine(tempDir.Path, "obs.json");

        using var handler = new VirtualCameraActionHandler(
            channel,
            obsPath,
            obsClient,
            isObsRunning: () => true);

        var offResult = await handler.ExecuteAsync(Context("vcam.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, offResult.Status);
        Assert.Equal("off", offResult.VerifiedState);
        Assert.False(obsClient.VirtualCamActive);
        Assert.True(handler.HasStoppedObsVirtualCam);
        Assert.Equal(1, obsClient.StopCalls);

        var restored = await handler.RestoreIfStoppedByUsAsync(CancellationToken.None);
        Assert.True(restored);
        Assert.True(obsClient.VirtualCamActive);
        Assert.False(handler.HasStoppedObsVirtualCam);
        Assert.Equal(1, obsClient.StartCalls);
    }

    [Fact]
    public async Task VcamToggle_TogglesObsAndCombinesWithPnpVirtualCameras()
    {
        var obsClient = new FakeObsVirtualCamClient { VirtualCamActive = true };
        var recordedIds = new List<string>();
        var channel = new FakeServiceChannel((actionId, _, _) =>
        {
            recordedIds.Add(actionId);
            return ValueTask.FromResult(new ActionHandlerResult
            {
                Status = ActionStatus.Ok,
                VerifiedState = "1 disabled",
                Message = "disabled",
                Items = new[]
                {
                    new ActionItemResult
                    {
                        ItemId = VirtualCam,
                        Status = ActionStatus.Ok,
                        PriorState = "enabled",
                        VerifiedState = "disabled",
                        Message = "disabled",
                    },
                },
            });
        });

        using var tempDir = new TempTestDir();
        using var handler = new VirtualCameraActionHandler(
            channel,
            Path.Combine(tempDir.Path, "obs.json"),
            obsClient,
            isObsRunning: () => true);

        var toggleOff = await handler.ExecuteAsync(Context("vcam.toggle"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, toggleOff.Status);
        Assert.Equal("off", toggleOff.VerifiedState);
        Assert.False(obsClient.VirtualCamActive);
        Assert.Contains("vcam.off", recordedIds);
        Assert.Equal(2, toggleOff.Items.Count);

        var pnpOnlyChannel = new FakeServiceChannel((actionId, _, _) =>
        {
            recordedIds.Add(actionId);
            return ValueTask.FromResult(ActionHandlerResult.Ok("none", "no PnP drivers"));
        });

        using var obsOnlyHandler = new VirtualCameraActionHandler(
            pnpOnlyChannel,
            Path.Combine(tempDir.Path, "obs.json"),
            obsClient,
            isObsRunning: () => true);

        var toggleOn = await obsOnlyHandler.ExecuteAsync(Context("vcam.toggle"), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, toggleOn.Status);
        Assert.Equal("on", toggleOn.VerifiedState);
        Assert.True(obsClient.VirtualCamActive);
    }

    [Fact]
    public async Task VcamOff_WhenOneTargetFails_ReportsPartialWithoutFakingAllOk()
    {
        var obsClient = new FakeObsVirtualCamClient { VirtualCamActive = true };
        var channel = new FakeServiceChannel((_, _, _) =>
            ValueTask.FromResult(ActionHandlerResult.Failed("pnputil access denied")));

        using var tempDir = new TempTestDir();
        using var handler = new VirtualCameraActionHandler(
            channel,
            Path.Combine(tempDir.Path, "obs.json"),
            obsClient,
            isObsRunning: () => true);

        var result = await handler.ExecuteAsync(Context("vcam.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.False(obsClient.VirtualCamActive);
        Assert.Equal(2, result.Items.Count);
    }

    [Fact]
    public async Task VcamOff_PortableModeWithoutObsRunning_FailsHonestly()
    {
        var obsClient = new FakeObsVirtualCamClient();
        using var tempDir = new TempTestDir();
        using var handler = new VirtualCameraActionHandler(
            serviceChannel: null,
            Path.Combine(tempDir.Path, "obs.json"),
            obsClient,
            isObsRunning: () => false);

        var result = await handler.ExecuteAsync(Context("vcam.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("portable mode", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, obsClient.StatusCalls);
    }

    [Fact]
    public async Task ServiceCameraHandler_VcamOff_DisablesOnlyVirtualCameraAndPreservesPhysicalCamera()
    {
        var controller = new FakeCameraDeviceController();
        controller.Add(PhysicalCam, CameraDeviceState.Enabled, "Physical USB Webcam", isVirtual: false);
        controller.Add(VirtualCam, CameraDeviceState.Enabled, "OBS Virtual Camera", isVirtual: true);

        var recorder = new RecordingDeviceRecorder();
        var handler = new CameraDeviceActionHandler(controller, recorder, new RecordingLogger());

        Assert.True(CameraDeviceActionHandler.Handles("vcam.off"));
        Assert.True(CameraDeviceActionHandler.Handles("vcam.on"));
        Assert.True(CameraDeviceActionHandler.Handles("vcam.toggle"));

        var result = await handler.ExecuteAsync(
            new ActionCommand { ActionId = "vcam.off", Trigger = "hotkey", Caller = "test" },
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(CameraDeviceState.Enabled, controller.ReadState(PhysicalCam));
        Assert.Equal(CameraDeviceState.Disabled, controller.ReadState(VirtualCam));

        var recorded = Assert.Single(recorder.Calls);
        var entry = Assert.Single(recorded.Disabled);
        Assert.Equal(VirtualCam, entry.InstanceId);
        Assert.Equal(StateVocabulary.Camera, entry.DeviceClass);
        Assert.Equal("vcam.off", entry.ActionId);
    }

    [Fact]
    public async Task ServiceCameraHandler_VcamOff_WithNoVirtualDrivers_ReturnsNone()
    {
        var controller = new FakeCameraDeviceController();
        controller.Add(PhysicalCam, CameraDeviceState.Enabled, "Physical USB Webcam", isVirtual: false);

        var recorder = new RecordingDeviceRecorder();
        var handler = new CameraDeviceActionHandler(controller, recorder, new RecordingLogger());

        var result = await handler.ExecuteAsync(
            new ActionCommand { ActionId = "vcam.off", Trigger = "hotkey", Caller = "test" },
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("none", result.VerifiedState);
        Assert.Empty(controller.Changes);
        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task VcamOff_RoutesObsTargetLocallyWithoutServiceCall_AndForwardsPnpTargetWithoutTouchingObs()
    {
        var obsClient = new FakeObsVirtualCamClient { VirtualCamActive = true };
        var captured = new List<(string ActionId, IpcActionExecutionOptions Options)>();
        var channel = new CapturingServiceChannel((actionId, _, options, _) =>
        {
            captured.Add((actionId, options));
            return ValueTask.FromResult(ActionHandlerResult.Ok("1 disabled", "PnP target disabled"));
        });

        using var tempDir = new TempTestDir();
        using var handler = new VirtualCameraActionHandler(
            channel,
            System.IO.Path.Combine(tempDir.Path, "obs.json"),
            obsClient,
            isObsRunning: () => true);

        // Obs target skips service channel entirely.
        var obsOnly = await handler.ExecuteAsync(
            Context("vcam.off") with { TargetDevice = "obs-virtualcam" },
            CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, obsOnly.Status);
        Assert.Empty(captured);
        Assert.Equal(1, obsClient.StopCalls);

        // Specific PnP target forwards target to service and skips OBS stop.
        obsClient.VirtualCamActive = true;
        var pnpOnly = await handler.ExecuteAsync(
            Context("vcam.off") with { TargetDevice = VirtualCam },
            CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, pnpOnly.Status);
        Assert.Equal(1, obsClient.StopCalls);
        var sent = Assert.Single(captured);
        Assert.Equal(VirtualCam, sent.Options.TargetDevice);
    }

    private sealed class CapturingServiceChannel(
        Func<string, string, IpcActionExecutionOptions, CancellationToken, ValueTask<ActionHandlerResult>> callback)
        : IPrivilegedActionChannel
    {
        public ValueTask<ActionHandlerResult> ExecuteAsync(
            string actionId,
            string trigger,
            CancellationToken cancellationToken) =>
            callback(actionId, trigger, default, cancellationToken);

        public ValueTask<ActionHandlerResult> ExecuteAsync(
            string actionId,
            string trigger,
            IpcActionExecutionOptions options,
            CancellationToken cancellationToken) =>
            callback(actionId, trigger, options, cancellationToken);
    }

    private static ActionContext Context(string actionId) =>
        new()
        {
            ActionId = actionId,
            DeviceKey = "vcam",
            Layer = ActionLayer.UserSession,
            Trigger = "hotkey",
        };

    private sealed class FakeServiceChannel(
        Func<string, string, CancellationToken, ValueTask<ActionHandlerResult>> callback)
        : IPrivilegedActionChannel
    {
        public ValueTask<ActionHandlerResult> ExecuteAsync(
            string actionId,
            string trigger,
            CancellationToken cancellationToken) =>
            callback(actionId, trigger, cancellationToken);
    }

    private sealed class FakeObsVirtualCamClient : IObsSceneClient
    {
        public bool VirtualCamActive { get; set; }

        public int StatusCalls { get; private set; }

        public int StopCalls { get; private set; }

        public int StartCalls { get; private set; }

        public Task<ObsOperationResult<string>> GetCurrentSceneAsync(
            ObsPrivacySettings settings,
            string? password,
            CancellationToken cancellationToken) =>
            Task.FromResult(ObsOperationResult<string>.Ok("Main"));

        public Task<ObsOperationResult<bool>> SetCurrentSceneAsync(
            ObsPrivacySettings settings,
            string? password,
            string sceneName,
            CancellationToken cancellationToken) =>
            Task.FromResult(ObsOperationResult<bool>.Ok(true));

        public Task<ObsOperationResult<ObsConnectionSnapshot>> TestConnectionAsync(
            ObsPrivacySettings settings,
            string? password,
            CancellationToken cancellationToken) =>
            Task.FromResult(ObsOperationResult<ObsConnectionSnapshot>.Ok(
                new ObsConnectionSnapshot("Main", new[] { "Main" })));

        public Task<ObsOperationResult<bool>> GetVirtualCamStatusAsync(
            ObsPrivacySettings settings,
            string? password,
            CancellationToken cancellationToken)
        {
            StatusCalls++;
            return Task.FromResult(ObsOperationResult<bool>.Ok(VirtualCamActive));
        }

        public Task<ObsOperationResult<bool>> StopVirtualCamAsync(
            ObsPrivacySettings settings,
            string? password,
            CancellationToken cancellationToken)
        {
            StopCalls++;
            VirtualCamActive = false;
            return Task.FromResult(ObsOperationResult<bool>.Ok(false));
        }

        public Task<ObsOperationResult<bool>> StartVirtualCamAsync(
            ObsPrivacySettings settings,
            string? password,
            CancellationToken cancellationToken)
        {
            StartCalls++;
            VirtualCamActive = true;
            return Task.FromResult(ObsOperationResult<bool>.Ok(true));
        }
    }

    private sealed class TempTestDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "DeviceControl_VcamTest_" + Guid.NewGuid().ToString("N"));

        public TempTestDir() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (Exception)
            {
            }
        }
    }
}
