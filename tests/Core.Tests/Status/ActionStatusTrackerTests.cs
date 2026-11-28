using System.Collections.Concurrent;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using Xunit;

namespace DeviceControl.Core.Tests.Status;

public sealed class ActionStatusTrackerTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 11, 23, 5, 0, 0, TimeSpan.Zero);

    [Fact]
    public void InitialSnapshot_ContainsAllFiveV1FamiliesAsUnknown()
    {
        var tracker = new ActionStatusTracker();

        var snapshot = tracker.GetSnapshot();

        Assert.Null(snapshot.LastCompletion);
        Assert.Null(snapshot.LastPanic);
        Assert.Equal(5, snapshot.Families.Count);

        var expectedFamilies = new[]
        {
            ConfigDeviceKind.Microphone,
            ConfigDeviceKind.Camera,
            ConfigDeviceKind.Bluetooth,
            ConfigDeviceKind.Wifi,
            ConfigDeviceKind.Ethernet,
        };

        foreach (var family in expectedFamilies)
        {
            Assert.True(snapshot.Families.TryGetValue(family, out var snapshotStatus));
            Assert.Equal(family, snapshotStatus.Family);
            Assert.Equal(VerifiedActionState.Unknown, snapshotStatus.State);
            Assert.Null(snapshotStatus.LastActionId);
            Assert.Null(snapshotStatus.LastStatus);

            var directStatus = tracker.GetFamily(family);
            Assert.Equal(snapshotStatus, directStatus);
        }

        var writable = Assert.IsAssignableFrom<IDictionary<ConfigDeviceKind, DeviceFamilyStatus>>(snapshot.Families);
        Assert.Throws<NotSupportedException>(() => writable.Clear());
    }

    [Theory]
    [InlineData("mic.off", "muted", ConfigDeviceKind.Microphone, VerifiedActionState.Off)]
    [InlineData("mic.on", "unmuted", ConfigDeviceKind.Microphone, VerifiedActionState.On)]
    [InlineData("mic.off", "2 muted", ConfigDeviceKind.Microphone, VerifiedActionState.Off)]
    [InlineData("mic.on", "2 unmuted", ConfigDeviceKind.Microphone, VerifiedActionState.On)]
    [InlineData("camera.off", "1 disabled", ConfigDeviceKind.Camera, VerifiedActionState.Off)]
    [InlineData("camera.on", "1 enabled", ConfigDeviceKind.Camera, VerifiedActionState.On)]
    [InlineData("bluetooth.off", "off", ConfigDeviceKind.Bluetooth, VerifiedActionState.Off)]
    [InlineData("bluetooth.off", "0 on", ConfigDeviceKind.Bluetooth, VerifiedActionState.Off)]
    [InlineData("bluetooth.on", "on", ConfigDeviceKind.Bluetooth, VerifiedActionState.On)]
    [InlineData("bluetooth.on", "1 on", ConfigDeviceKind.Bluetooth, VerifiedActionState.On)]
    [InlineData("wifi.off", "1 disabled", ConfigDeviceKind.Wifi, VerifiedActionState.Off)]
    [InlineData("wifi.on", "1 enabled", ConfigDeviceKind.Wifi, VerifiedActionState.On)]
    [InlineData("ethernet.off", "disabled", ConfigDeviceKind.Ethernet, VerifiedActionState.Off)]
    [InlineData("ethernet.off", "2 disabled", ConfigDeviceKind.Ethernet, VerifiedActionState.Off)]
    [InlineData("ethernet.on", "enabled", ConfigDeviceKind.Ethernet, VerifiedActionState.On)]
    [InlineData("mic.toggle", "  MUTED  ", ConfigDeviceKind.Microphone, VerifiedActionState.Off)]
    [InlineData("camera.toggle", " Enabled ", ConfigDeviceKind.Camera, VerifiedActionState.On)]
    [InlineData("mic.off", "muted 1/1 endpoint(s)", ConfigDeviceKind.Microphone, VerifiedActionState.Off)]
    [InlineData("mic.on", "unmuted 2/2 endpoint(s)", ConfigDeviceKind.Microphone, VerifiedActionState.On)]
    [InlineData("bluetooth.off", "off 1/1", ConfigDeviceKind.Bluetooth, VerifiedActionState.Off)]
    [InlineData("bluetooth.on", "on 2/2", ConfigDeviceKind.Bluetooth, VerifiedActionState.On)]
    public void OnCompleted_OkWithVerifiedReadback_TransitionsFamilyStateAndMetadata(
        string actionId,
        string verifiedReadback,
        ConfigDeviceKind expectedFamily,
        VerifiedActionState expectedState)
    {
        var tracker = new ActionStatusTracker();
        var duration = TimeSpan.FromMilliseconds(142);
        var timestamp = BaseTime.AddSeconds(5);

        var completed = CreateCompletion(
            actionId: actionId,
            status: ActionStatus.Ok,
            verifiedState: verifiedReadback,
            mechanism: "test-mechanism",
            message: "ok message",
            detail: "ok detail",
            duration: duration,
            timestamp: timestamp);

        tracker.OnCompleted(completed);

        var familyStatus = tracker.GetFamily(expectedFamily);
        Assert.Equal(expectedState, familyStatus.State);
        Assert.Equal(actionId, familyStatus.LastActionId);
        Assert.Equal(ActionStatus.Ok, familyStatus.LastStatus);
        Assert.Equal("test-mechanism", familyStatus.Mechanism);
        Assert.Equal(verifiedReadback, familyStatus.VerifiedState);
        Assert.Equal("ok message", familyStatus.Message);
        Assert.Equal("ok detail", familyStatus.Detail);
        Assert.Equal(duration, familyStatus.LastDuration);
        Assert.Equal(timestamp, familyStatus.UpdatedAt);

        var snapshot = tracker.GetSnapshot();
        Assert.Equal(completed, snapshot.LastCompletion);
    }

    [Theory]
    [InlineData(ActionStatus.Failed, null, null)]
    [InlineData(ActionStatus.Failed, null, "off")]
    [InlineData(ActionStatus.Failed, null, "1 disabled")]
    [InlineData(ActionStatus.Failed, ActionFailureKind.TimedOut, null)]
    [InlineData(ActionStatus.Failed, ActionFailureKind.TimedOut, "muted")]
    [InlineData(ActionStatus.Failed, ActionFailureKind.Cancelled, null)]
    [InlineData(ActionStatus.Failed, ActionFailureKind.HandlerError, null)]
    [InlineData(ActionStatus.Failed, ActionFailureKind.ContractViolation, "disabled")]
    [InlineData(ActionStatus.Ok, ActionFailureKind.ContractViolation, "off")]
    [InlineData(ActionStatus.Partial, null, "1 disabled")]
    [InlineData(ActionStatus.Partial, null, "1 enabled, 1 disabled")]
    [InlineData(ActionStatus.Ok, null, null)]
    [InlineData(ActionStatus.Ok, null, "")]
    [InlineData(ActionStatus.Ok, null, "   ")]
    [InlineData(ActionStatus.Ok, null, "unknown")]
    [InlineData(ActionStatus.Ok, null, "no camera devices")]
    [InlineData(ActionStatus.Ok, null, "no bluetooth radios")]
    [InlineData(ActionStatus.Ok, null, "0 disabled")]
    [InlineData(ActionStatus.Ok, null, "0 muted")]
    [InlineData(ActionStatus.Ok, null, "0 enabled")]
    [InlineData(ActionStatus.Ok, null, "1 enabled, 1 disabled")]
    [InlineData(ActionStatus.Ok, null, "muted 0/1 endpoint(s)")]
    [InlineData(ActionStatus.Ok, null, "muted 1/2 endpoint(s)")]
    [InlineData(ActionStatus.Ok, null, "off 1/2")]
    [InlineData(ActionStatus.Ok, null, "off 0/0")]
    [InlineData(ActionStatus.Partial, null, "muted 1/2 endpoint(s)")]
    [InlineData(ActionStatus.Partial, null, "off 1/2")]
    public void OnCompleted_NonOkOrUnreadableReadback_NeverProducesOff(
        ActionStatus status,
        ActionFailureKind? failure,
        string? verifiedState)
    {
        var tracker = new ActionStatusTracker();

        // Start from a verified Off state to ensure a subsequent failure/unreadable readback
        // never keeps or fabricates Off.
        tracker.OnCompleted(CreateCompletion("camera.off", ActionStatus.Ok, "1 disabled"));
        Assert.Equal(VerifiedActionState.Off, tracker.GetFamily(ConfigDeviceKind.Camera).State);

        var failureCompletion = CreateCompletion(
            actionId: "camera.off",
            status: status,
            verifiedState: verifiedState,
            failure: failure,
            mechanism: "device-disable",
            message: "failed msg",
            detail: "failed detail",
            duration: TimeSpan.FromMilliseconds(987));

        tracker.OnCompleted(failureCompletion);

        var camera = tracker.GetFamily(ConfigDeviceKind.Camera);
        Assert.NotEqual(VerifiedActionState.Off, camera.State);
        Assert.Equal(VerifiedActionState.Unknown, camera.State);
        Assert.Equal(status, camera.LastStatus);
        Assert.Equal("device-disable", camera.Mechanism);
        Assert.Equal("failed msg", camera.Message);
        Assert.Equal("failed detail", camera.Detail);
        Assert.Equal(TimeSpan.FromMilliseconds(987), camera.LastDuration);
    }

    [Fact]
    public void OnCompleted_FailedOrPartialWithStrictOnReadback_ReportsOnNotOff()
    {
        var tracker = new ActionStatusTracker();

        tracker.OnCompleted(CreateCompletion(
            actionId: "mic.off",
            status: ActionStatus.Failed,
            verifiedState: "unmuted",
            failure: ActionFailureKind.HandlerError,
            message: "mute failed; mic remains open"));

        var mic = tracker.GetFamily(ConfigDeviceKind.Microphone);
        Assert.Equal(VerifiedActionState.On, mic.State);
        Assert.Equal(ActionStatus.Failed, mic.LastStatus);
        Assert.Equal("mute failed; mic remains open", mic.Message);
    }

    [Fact]
    public void OnCompleted_SuppressedByRepeatGuard_IsIgnoredCompletely()
    {
        var tracker = new ActionStatusTracker();
        var initialOk = CreateCompletion("mic.off", ActionStatus.Ok, "muted", timestamp: BaseTime);
        tracker.OnCompleted(initialOk);

        var changedCount = 0;
        tracker.Changed += _ => Interlocked.Increment(ref changedCount);

        var suppressed = CreateCompletion(
            actionId: "mic.on",
            status: ActionStatus.Failed,
            verifiedState: null,
            failure: ActionFailureKind.SuppressedByRepeatGuard,
            message: "repeat guard",
            timestamp: BaseTime.AddMilliseconds(50));

        tracker.OnCompleted(suppressed);

        Assert.Equal(0, changedCount);
        var mic = tracker.GetFamily(ConfigDeviceKind.Microphone);
        Assert.Equal(VerifiedActionState.Off, mic.State);
        Assert.Equal("mic.off", mic.LastActionId);
        Assert.Equal(initialOk, tracker.GetSnapshot().LastCompletion);
    }

    [Fact]
    public void OnCompleted_PanicAll_UpdatesLastPanicWithoutGuessingFamilyStates()
    {
        var tracker = new ActionStatusTracker();
        tracker.OnCompleted(CreateCompletion("mic.off", ActionStatus.Ok, "muted"));

        var panic = CreateCompletion(
            actionId: ConfigActionCatalog.PanicAll,
            status: ActionStatus.Ok,
            verifiedState: "5/5 off",
            mechanism: "panic-composite",
            timestamp: BaseTime.AddSeconds(10));

        tracker.OnCompleted(panic);

        var snapshot = tracker.GetSnapshot();
        Assert.Equal(panic, snapshot.LastPanic);
        Assert.Equal(panic, snapshot.LastCompletion);
        Assert.Equal(VerifiedActionState.Off, snapshot.Families[ConfigDeviceKind.Microphone].State);
        Assert.Equal(VerifiedActionState.Unknown, snapshot.Families[ConfigDeviceKind.Camera].State);
        Assert.Equal(VerifiedActionState.Unknown, snapshot.Families[ConfigDeviceKind.Bluetooth].State);
        Assert.Equal(VerifiedActionState.Unknown, snapshot.Families[ConfigDeviceKind.Wifi].State);
        Assert.Equal(VerifiedActionState.Unknown, snapshot.Families[ConfigDeviceKind.Ethernet].State);
    }

    [Fact]
    public void OnCompleted_ChangedEventFiresOutsideLock()
    {
        var tracker = new ActionStatusTracker();
        ActionStatusSnapshot? observedSnapshot = null;
        ActionStatusSnapshot? crossThreadSnapshot = null;
        DeviceFamilyStatus? crossThreadFamily = null;

        tracker.Changed += snapshot =>
        {
            observedSnapshot = snapshot;

            // Reading the tracker from another thread inside the Changed callback would deadlock
            // if OnCompleted held the internal lock while invoking Changed.
            var readTask = Task.Run(() =>
            {
                crossThreadSnapshot = tracker.GetSnapshot();
                crossThreadFamily = tracker.GetFamily(ConfigDeviceKind.Wifi);
            });

            Assert.True(readTask.Wait(TimeSpan.FromSeconds(2)), "Changed event invoked while holding lock.");
        };

        var completion = CreateCompletion("wifi.off", ActionStatus.Ok, "1 disabled", mechanism: "device-disable");
        tracker.OnCompleted(completion);

        Assert.NotNull(observedSnapshot);
        Assert.Same(observedSnapshot, crossThreadSnapshot);
        Assert.Equal(VerifiedActionState.Off, crossThreadFamily?.State);
        Assert.Equal(completion, observedSnapshot!.LastCompletion);
    }

    [Fact]
    public async Task ConcurrentOnCompletedAndGetSnapshot_RemainsConsistentAndThreadSafe()
    {
        var tracker = new ActionStatusTracker();
        var exceptions = new ConcurrentQueue<Exception>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var actions = new[]
        {
            ("mic.off", ActionStatus.Ok, "muted"),
            ("mic.on", ActionStatus.Ok, "unmuted"),
            ("camera.off", ActionStatus.Ok, "1 disabled"),
            ("camera.off", ActionStatus.Failed, "unknown"),
            ("bluetooth.off", ActionStatus.Ok, "0 on"),
            ("wifi.off", ActionStatus.Partial, "1 disabled"),
            ("ethernet.on", ActionStatus.Ok, "enabled"),
            (ConfigActionCatalog.PanicAll, ActionStatus.Ok, "5/5 off"),
        };

        var writers = Enumerable.Range(0, 4).Select(workerId => Task.Run(() =>
        {
            try
            {
                for (var i = 0; i < 250; i++)
                {
                    var (actionId, status, verified) = actions[(workerId + i) % actions.Length];
                    tracker.OnCompleted(CreateCompletion(
                        actionId,
                        status,
                        verified,
                        timestamp: BaseTime.AddMilliseconds(i)));
                }
            }
            catch (Exception ex)
            {
                exceptions.Enqueue(ex);
            }
        }, cts.Token));

        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            try
            {
                for (var i = 0; i < 400; i++)
                {
                    var snapshot = tracker.GetSnapshot();
                    Assert.Equal(5, snapshot.Families.Count);
                    foreach (var family in ActionStatusSnapshot.V1Families)
                    {
                        var status = snapshot.Families[family];
                        Assert.Equal(family, status.Family);
                        Assert.True(Enum.IsDefined(status.State));
                        if (status.LastStatus is ActionStatus.Failed or ActionStatus.Partial)
                        {
                            Assert.NotEqual(VerifiedActionState.Off, status.State);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                exceptions.Enqueue(ex);
            }
        }, cts.Token));

        await Task.WhenAll(writers.Concat(readers));
        Assert.Empty(exceptions);
    }

    [Fact]
    public void RecordRestoreCompleted_True_TransitionsOffToOn_ClearsFailures_PreservesUnknown_AndFiresChanged()
    {
        var tracker = new ActionStatusTracker();
        tracker.OnCompleted(CreateCompletion("mic.off", ActionStatus.Ok, "muted", timestamp: BaseTime));
        tracker.OnCompleted(CreateCompletion("camera.off", ActionStatus.Failed, null, ActionFailureKind.HandlerError, message: "camera error", detail: "detail", timestamp: BaseTime.AddSeconds(1)));
        tracker.OnCompleted(CreateCompletion("wifi.off", ActionStatus.Partial, "1 disabled", message: "partial wifi", detail: "wifi detail", timestamp: BaseTime.AddSeconds(2)));
        tracker.OnCompleted(CreateCompletion("bluetooth.on", ActionStatus.Failed, "on", ActionFailureKind.HandlerError, message: "bt err", timestamp: BaseTime.AddSeconds(3)));
        // Ethernet remains untouched (Unknown).

        var snapshots = new List<ActionStatusSnapshot>();
        tracker.Changed += snapshots.Add;

        var restoreTime = BaseTime.AddSeconds(20);
        tracker.RecordRestoreCompleted(completedFully: true, message: "Restored 2 change(s).", timestamp: restoreTime);

        var changed = Assert.Single(snapshots);

        var mic = changed.Families[ConfigDeviceKind.Microphone];
        Assert.Equal(VerifiedActionState.On, mic.State);
        Assert.Equal(ConfigActionCatalog.PanicRestore, mic.LastActionId);
        Assert.Equal(ActionStatus.Ok, mic.LastStatus);
        Assert.Equal("recovery-restore", mic.Mechanism);
        Assert.Equal("restored", mic.VerifiedState);
        Assert.Equal("Restored 2 change(s).", mic.Message);
        Assert.Null(mic.Detail);
        Assert.Equal(restoreTime, mic.UpdatedAt);

        var camera = changed.Families[ConfigDeviceKind.Camera];
        Assert.Equal(VerifiedActionState.Unknown, camera.State);
        Assert.Equal(ActionStatus.Ok, camera.LastStatus);
        Assert.Equal("Restored 2 change(s).", camera.Message);
        Assert.Null(camera.Detail);
        Assert.Equal(restoreTime, camera.UpdatedAt);

        var wifi = changed.Families[ConfigDeviceKind.Wifi];
        Assert.Equal(VerifiedActionState.Unknown, wifi.State);
        Assert.Equal(ActionStatus.Ok, wifi.LastStatus);
        Assert.Equal("Restored 2 change(s).", wifi.Message);
        Assert.Null(wifi.Detail);
        Assert.Equal(restoreTime, wifi.UpdatedAt);

        var bluetooth = changed.Families[ConfigDeviceKind.Bluetooth];
        Assert.Equal(VerifiedActionState.On, bluetooth.State);
        Assert.Equal(ActionStatus.Ok, bluetooth.LastStatus);
        Assert.Equal("Restored 2 change(s).", bluetooth.Message);
        Assert.Null(bluetooth.Detail);
        Assert.Equal(restoreTime, bluetooth.UpdatedAt);

        var ethernet = changed.Families[ConfigDeviceKind.Ethernet];
        Assert.Equal(VerifiedActionState.Unknown, ethernet.State);
        Assert.Null(ethernet.LastStatus);
        Assert.Null(ethernet.LastActionId);
    }

    [Fact]
    public void RecordRestoreCompleted_False_PreservesOffAndDoesNotFireChanged()
    {
        var tracker = new ActionStatusTracker();
        tracker.OnCompleted(CreateCompletion("mic.off", ActionStatus.Ok, "muted", timestamp: BaseTime));
        tracker.OnCompleted(CreateCompletion("camera.off", ActionStatus.Failed, null, ActionFailureKind.HandlerError, message: "camera error", timestamp: BaseTime.AddSeconds(1)));

        var changedCount = 0;
        tracker.Changed += _ => Interlocked.Increment(ref changedCount);

        tracker.RecordRestoreCompleted(completedFully: false, message: "partial restore", timestamp: BaseTime.AddSeconds(5));

        Assert.Equal(0, changedCount);
        Assert.Equal(VerifiedActionState.Off, tracker.GetFamily(ConfigDeviceKind.Microphone).State);
        Assert.Equal(ActionStatus.Failed, tracker.GetFamily(ConfigDeviceKind.Camera).LastStatus);
    }

    private static ActionCompleted CreateCompletion(
        string actionId,
        ActionStatus status,
        string? verifiedState,
        ActionFailureKind? failure = null,
        string mechanism = "test-mechanism",
        string? message = null,
        string? detail = null,
        TimeSpan? duration = null,
        DateTimeOffset? timestamp = null)
    {
        var elapsed = duration ?? TimeSpan.FromMilliseconds(25);
        return new ActionCompleted
        {
            Timestamp = timestamp ?? BaseTime,
            ActionId = actionId,
            DeviceKey = "test-key",
            Trigger = "hotkey",
            Layer = ActionLayer.L1OperatingSystem,
            Duration = elapsed,
            Result = new ActionResult
            {
                ActionId = actionId,
                DeviceKey = "test-key",
                Layer = ActionLayer.L1OperatingSystem,
                Status = status,
                Mechanism = mechanism,
                Duration = elapsed,
                VerifiedState = verifiedState,
                Message = message,
                Detail = detail,
                Failure = failure,
            },
        };
    }
}
