using DeviceControl.Core.Actions;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Actions.Camera;
using DeviceControl.Service.Windows.State;
using Xunit;
using RecordingLogger = DeviceControl.Integration.Windows.Ipc.RecordingLogger;

namespace DeviceControl.Integration.Windows.Camera;

public sealed class CameraDeviceActionHandlerTests
{
    private const string CameraA = @"USB\VID_0001&PID_0001\A";
    private const string CameraB = @"USB\VID_0001&PID_0001\B";

    private static ActionCommand Command(string actionId, string trigger = "hotkey") =>
        new()
        {
            ActionId = actionId,
            Trigger = trigger,
            Caller = "test-caller",
        };

    private static (CameraDeviceActionHandler Handler,
        FakeCameraDeviceController Controller,
        RecordingDeviceRecorder Recorder,
        RecordingLogger Logger) Create()
    {
        var controller = new FakeCameraDeviceController();
        var recorder = new RecordingDeviceRecorder();
        var logger = new RecordingLogger();

        return (new CameraDeviceActionHandler(controller, recorder, logger), controller, recorder, logger);
    }

    [Fact]
    public async Task Off_DisablesEveryEnabledCameraAndRecordsIt()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Enabled);
        controller.Add(CameraB, CameraDeviceState.Enabled);

        var result = await handler.ExecuteAsync(Command("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("2 disabled", result.VerifiedState);
        Assert.Equal(2, result.Items.Count);
        Assert.All(result.Items, item => Assert.Equal(ActionStatus.Ok, item.Status));
        Assert.All(result.Items, item => Assert.Equal("disabled", item.VerifiedState));
        Assert.All(result.Items, item => Assert.Equal("enabled", item.PriorState));

        Assert.Equal(2, recorder.Calls.Count);
        Assert.All(recorder.Calls, call => Assert.Single(call.Disabled));
        Assert.All(recorder.Calls, call => Assert.Empty(call.Reenabled));
        Assert.Equal(
            new[] { CameraA, CameraB },
            recorder.Calls.Select(call => call.Disabled[0].InstanceId).ToArray());
        Assert.All(
            recorder.Calls,
            call => Assert.Equal("camera.off", call.Disabled[0].ActionId));
        Assert.All(
            recorder.Calls,
            call => Assert.Equal(StateVocabulary.Camera, call.Disabled[0].DeviceClass));
    }

    [Fact]
    public async Task Off_LeavesAnAlreadyDisabledCameraAloneAndDoesNotRecordIt()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Enabled);
        controller.Add(CameraB, CameraDeviceState.Disabled);

        var result = await handler.ExecuteAsync(Command("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Single(controller.Changes);
        Assert.Equal(CameraA, controller.Changes[0].InstanceId);

        var call = Assert.Single(recorder.Calls);
        var entry = Assert.Single(call.Disabled);
        Assert.Equal(CameraA, entry.InstanceId);

        var untouched = Assert.Single(result.Items, item => item.ItemId == CameraB);
        Assert.Equal("disabled", untouched.PriorState);
        Assert.Equal("disabled", untouched.VerifiedState);
    }

    [Fact]
    public async Task Off_WithAnUnreadableDevice_FailsItWithoutChangingIt()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Unknown);

        var result = await handler.ExecuteAsync(Command("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Empty(controller.Changes);
        Assert.Empty(recorder.Calls);

        var item = Assert.Single(result.Items);
        Assert.Equal(ActionStatus.Failed, item.Status);
        Assert.Equal("unknown", item.PriorState);
        Assert.Equal("unknown", item.VerifiedState);
        Assert.Contains("could not be read", item.Message);
    }

    [Fact]
    public async Task Off_WhenTheDeviceDoesNotReachTheRequestedState_ReportsTheReadback()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Enabled);
        controller.ApplyChanges = false;

        var result = await handler.ExecuteAsync(Command("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);

        // The record was written first and cleared again when the node stayed enabled.
        Assert.Equal(2, recorder.Calls.Count);
        Assert.Single(recorder.Calls[0].Disabled);
        Assert.Equal(new[] { CameraA }, recorder.Calls[1].Reenabled);

        var item = Assert.Single(result.Items);
        Assert.Equal(ActionStatus.Failed, item.Status);
        Assert.Equal("enabled", item.PriorState);
        Assert.Equal("enabled", item.VerifiedState);
        Assert.Contains("readback enabled", item.Detail);
    }

    [Fact]
    public async Task On_EnablesDisabledCamerasAndClearsTheirRecords()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Disabled);
        controller.Add(CameraB, CameraDeviceState.Disabled);

        var result = await handler.ExecuteAsync(Command("camera.on"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("2 enabled", result.VerifiedState);

        Assert.Equal(2, recorder.Calls.Count);
        Assert.All(recorder.Calls, call => Assert.Empty(call.Disabled));
        Assert.Equal(
            new[] { CameraA, CameraB },
            recorder.Calls.Select(call => Assert.Single(call.Reenabled)).ToArray());
    }

    [Fact]
    public async Task Toggle_WhenAnyCameraIsOn_DisablesThem()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Enabled);
        controller.Add(CameraB, CameraDeviceState.Disabled);

        var result = await handler.ExecuteAsync(Command("camera.toggle"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.All(controller.Changes, change => Assert.False(change.Enabled));

        var call = Assert.Single(recorder.Calls);
        var entry = Assert.Single(call.Disabled);
        Assert.Equal(CameraA, entry.InstanceId);
        Assert.Empty(call.Reenabled);
    }

    [Fact]
    public async Task Toggle_WhenNoCameraIsOn_EnablesThem()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Disabled);
        controller.Add(CameraB, CameraDeviceState.Disabled);

        var result = await handler.ExecuteAsync(Command("camera.toggle"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.All(controller.Changes, change => Assert.True(change.Enabled));

        Assert.Equal(2, recorder.Calls.Count);
        Assert.All(recorder.Calls, call => Assert.Empty(call.Disabled));
        Assert.Equal(
            new[] { CameraA, CameraB },
            recorder.Calls.Select(call => Assert.Single(call.Reenabled)).ToArray());
    }

    [Fact]
    public async Task Toggle_WhenNoStateCanBeRead_FailsWithoutTouchingAnything()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Unknown);

        var result = await handler.ExecuteAsync(Command("camera.toggle"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Empty(controller.Changes);
        Assert.Empty(recorder.Calls);
    }

    [Fact]
    public async Task NoDevices_IsOkAndNothingIsRecorded()
    {
        var (handler, controller, recorder, _) = Create();

        var result = await handler.ExecuteAsync(Command("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("no camera devices", result.VerifiedState);
        Assert.Empty(recorder.Calls);
        Assert.Equal(1, controller.EnumerateCalls);
    }

    [Fact]
    public async Task WhenTheChangeCannotBeRecorded_TheCameraIsNotTouched()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Enabled);
        recorder.Answer = _ => DeviceRecordOutcome.Refused("the state file is read-only");

        var result = await handler.ExecuteAsync(Command("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal("the state file is read-only", result.Detail);

        // The record is written before the device change, so a refusal means no disable at all.
        Assert.Empty(controller.Changes);

        var item = Assert.Single(result.Items);
        Assert.Equal(ActionStatus.Failed, item.Status);
        Assert.Equal("enabled", item.VerifiedState);
        Assert.Contains("not disabled", item.Message);
        Assert.Contains("left alone", result.Message);
    }

    [Fact]
    public async Task WhenTheRecordCannotBeClearedAfterEnable_TheHardwareOutcomeStanding()
    {
        var (handler, controller, recorder, logger) = Create();
        controller.Add(CameraA, CameraDeviceState.Disabled);
        recorder.Answer = _ => DeviceRecordOutcome.Refused("the state file is read-only");

        var result = await handler.ExecuteAsync(Command("camera.on"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("1 enabled", result.VerifiedState);
        Assert.Contains("could not be cleared", result.Message);
        Assert.Contains(logger.Entries, entry => entry.Event == "camera.record_failed");

        // The enable is kept: it is what the user asked for, and a stale record is harmless.
        Assert.Equal(new[] { (CameraA, true) }, controller.Changes.ToArray());
    }

    [Fact]
    public async Task Off_WhenTheReadbackTimesOut_StillRecordsTheDisabledCamera()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Enabled);

        // The disable took effect, but the verification window never observed a readable state.
        controller.OnWait = (id, _) =>
        {
            controller.SetState(id, CameraDeviceState.Unknown);
            return CameraDeviceState.Unknown;
        };

        var result = await handler.ExecuteAsync(Command("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);

        // The record follows the readback, not the item status: a camera that may be disabled
        // must stay recoverable.
        var call = Assert.Single(recorder.Calls);
        Assert.Equal(CameraA, Assert.Single(call.Disabled).InstanceId);
    }

    [Fact]
    public async Task Off_WhenTheControllerThrowsAfterDisabling_ReportsTheReadbackAndRecordsIt()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Enabled);
        controller.OnChange = (id, _) =>
        {
            controller.SetState(id, CameraDeviceState.Disabled);
            throw new InvalidOperationException("the command failed");
        };

        var result = await handler.ExecuteAsync(Command("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);

        var item = Assert.Single(result.Items);
        Assert.Equal(ActionStatus.Ok, item.Status);
        Assert.Equal("disabled", item.VerifiedState);
        Assert.Contains("the command failed", item.Detail);

        Assert.Single(Assert.Single(recorder.Calls).Disabled);
    }

    [Fact]
    public async Task ANonCameraAction_IsFailedWithoutEnumeration()
    {
        var (handler, controller, _, _) = Create();

        var result = await handler.ExecuteAsync(Command("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(0, controller.EnumerateCalls);
    }

    [Fact]
    public async Task ACancelledRequest_DoesNotTouchTheDevice()
    {
        var (handler, controller, _, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Enabled);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await handler.ExecuteAsync(Command("camera.off"), cancellation.Token));

        Assert.Empty(controller.Changes);
        Assert.Equal(0, controller.EnumerateCalls);
    }

    [Fact]
    public async Task On_WhenPnputilTimesOut_UsesReadbackToReportSuccessOrTimeoutFailure()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Disabled);
        controller.OnChange = (_, _) => new CameraDeviceChange
        {
            Started = true,
            TimedOut = true,
            ExitCode = -1,
            Detail = "pnputil did not finish within 8 seconds",
        };

        var okResult = await handler.ExecuteAsync(Command("camera.on"), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, okResult.Status);
        Assert.Equal("1 enabled", okResult.VerifiedState);
        Assert.Equal(new[] { CameraA }, Assert.Single(recorder.Calls).Reenabled);

        controller.SetState(CameraA, CameraDeviceState.Disabled);
        controller.ApplyChanges = false;
        var failedResult = await handler.ExecuteAsync(Command("camera.on"), CancellationToken.None);
        Assert.Equal(ActionStatus.Failed, failedResult.Status);
        var failedItem = Assert.Single(failedResult.Items);
        Assert.Contains("timed out", failedItem.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("readback disabled", failedItem.Detail);
    }

    [Fact]
    public async Task Off_WithTargetDevice_DisablesOnlyTargetedCameraAndFailsClosedOnMissing()
    {
        var (handler, controller, recorder, _) = Create();
        controller.Add(CameraA, CameraDeviceState.Enabled, description: "Primary Webcam");
        controller.Add(CameraB, CameraDeviceState.Enabled, description: "Secondary Webcam");
        var vcamId = @"ROOT\MEDIA\OBS_VIRTUALCAM";
        controller.Add(vcamId, CameraDeviceState.Enabled, description: "OBS Virtual Camera", isVirtual: true);

        // Target CameraA specifically by instance ID -> CameraB and vcam stay untouched.
        var targeted = await handler.ExecuteAsync(
            Command("camera.off") with { TargetDevice = CameraA },
            CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, targeted.Status);
        Assert.Equal(CameraDeviceState.Disabled, controller.ReadState(CameraA));
        Assert.Equal(CameraDeviceState.Enabled, controller.ReadState(CameraB));
        Assert.Equal(CameraDeviceState.Enabled, controller.ReadState(vcamId));
        Assert.Equal(CameraA, Assert.Single(recorder.Calls).Disabled[0].InstanceId);

        // Physical camera ID passed to vcam.off fails closed without calling SetEnabledAsync.
        var changeCountBefore = controller.Changes.Count;
        var crossFamily = await handler.ExecuteAsync(
            Command("vcam.off") with { TargetDevice = CameraB },
            CancellationToken.None);
        Assert.Equal(ActionStatus.Failed, crossFamily.Status);
        Assert.Equal(changeCountBefore, controller.Changes.Count);

        // Unknown / injected target string never reaches SetEnabledAsync.
        var unknown = await handler.ExecuteAsync(
            Command("camera.off") with { TargetDevice = @"NONEXISTENT\CAM\99" },
            CancellationToken.None);
        Assert.Equal(ActionStatus.Failed, unknown.Status);
        Assert.Equal(changeCountBefore, controller.Changes.Count);
    }
}
