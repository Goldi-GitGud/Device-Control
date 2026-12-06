using DeviceControl.Service.Windows.Actions.Camera;
using DeviceControl.Service.Windows.State;
using Xunit;

namespace DeviceControl.Integration.Windows.Camera;

public sealed class CameraDeviceRestorerTests
{
    private const string CameraA = @"USB\VID_0001&PID_0001\A";

    private static StateDeviceEntry Entry(
        string instanceId = CameraA,
        string deviceClass = StateVocabulary.Camera,
        bool priorEnabled = true) =>
        new()
        {
            InstanceId = instanceId,
            DeviceClass = deviceClass,
            PriorEnabled = priorEnabled,
            ActionId = "camera.off",
        };

    private static (CameraDeviceRestorer Restorer, FakeCameraDeviceController Controller) Create()
    {
        var controller = new FakeCameraDeviceController();
        return (new CameraDeviceRestorer(controller), controller);
    }

    [Fact]
    public async Task ADisabledCamera_IsEnabledAndVerified()
    {
        var (restorer, controller) = Create();
        controller.Add(CameraA, CameraDeviceState.Disabled);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Restored, attempt.Kind);
        Assert.True(attempt.IsResolved);
        Assert.Equal(new[] { (CameraA, true) }, controller.Changes.ToArray());
    }

    [Fact]
    public async Task AnEnabledCamera_IsAlreadyRestored()
    {
        var (restorer, controller) = Create();
        controller.Add(CameraA, CameraDeviceState.Enabled);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.AlreadyRestored, attempt.Kind);
        Assert.Empty(controller.Changes);
    }

    [Fact]
    public async Task ADeviceDisabledBeforeTheService_LeavesItDisabled()
    {
        var (restorer, controller) = Create();
        controller.Add(CameraA, CameraDeviceState.Disabled);

        var attempt = await restorer.RestoreAsync(
            Entry(priorEnabled: false),
            CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.AlreadyRestored, attempt.Kind);
        Assert.Empty(controller.Changes);
    }

    [Fact]
    public async Task AnEntryForAnotherClass_IsSkippedAndKept()
    {
        var (restorer, controller) = Create();
        controller.Add(CameraA, CameraDeviceState.Disabled);

        var attempt = await restorer.RestoreAsync(
            Entry(deviceClass: StateVocabulary.Wifi),
            CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Skipped, attempt.Kind);
        Assert.True(attempt.KeepEntry);
        Assert.Empty(controller.Changes);
    }

    [Fact]
    public async Task AnUnpluggedCamera_IsSkippedAndItsEntryDropped()
    {
        var (restorer, controller) = Create();
        controller.Add(CameraA, CameraDeviceState.Disabled);

        // The state is unreadable and the device is absent from the present-only enumeration.
        var attempt = await restorer.RestoreAsync(
            Entry(instanceId: @"USB\VID_0001&PID_0001\GONE"),
            CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Skipped, attempt.Kind);
        Assert.False(attempt.KeepEntry);
    }

    [Fact]
    public async Task APresentButUnreadableCamera_IsFailedAndKept()
    {
        var (restorer, controller) = Create();
        controller.Add(CameraA, CameraDeviceState.Unknown);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Failed, attempt.Kind);
        Assert.True(attempt.KeepEntry);
        Assert.Empty(controller.Changes);
    }

    [Fact]
    public async Task AnEnableThatDoesNotTake_ReportsTheReadback()
    {
        var (restorer, controller) = Create();
        controller.Add(CameraA, CameraDeviceState.Disabled);
        controller.ApplyChanges = false;

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Failed, attempt.Kind);
        Assert.True(attempt.KeepEntry);
        Assert.Contains("readback disabled", attempt.Detail);
    }

    [Fact]
    public async Task ACommandThatCannotStart_IsFailed()
    {
        var (restorer, controller) = Create();
        controller.Add(CameraA, CameraDeviceState.Disabled);
        controller.OnChange = (_, _) => new CameraDeviceChange
        {
            Started = false,
            ExitCode = -1,
            Detail = "pnputil could not be started",
        };

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Failed, attempt.Kind);
        Assert.Contains("could not be started", attempt.Detail);
    }

    [Fact]
    public async Task ACommandThatTimesOut_UsesReadbackToReportRestoredOrTimedOut()
    {
        var (restorer, controller) = Create();
        controller.Add(CameraA, CameraDeviceState.Disabled);
        controller.OnChange = (_, _) => new CameraDeviceChange
        {
            Started = true,
            TimedOut = true,
            ExitCode = -1,
            Detail = "pnputil did not finish within 8 seconds",
        };

        var restored = await restorer.RestoreAsync(Entry(), CancellationToken.None);
        Assert.Equal(RestoreAttemptKind.Restored, restored.Kind);
        Assert.True(restored.IsResolved);

        controller.SetState(CameraA, CameraDeviceState.Disabled);
        controller.ApplyChanges = false;

        var timedOut = await restorer.RestoreAsync(Entry(), CancellationToken.None);
        Assert.Equal(RestoreAttemptKind.Failed, timedOut.Kind);
        Assert.True(timedOut.KeepEntry);
        Assert.Contains("timed out", timedOut.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("readback disabled", timedOut.Detail);
    }
}
