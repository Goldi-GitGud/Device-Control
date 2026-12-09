using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class ActionNotificationPresenterTests
{
    [Fact]
    public void RepeatGuardSuppression_IsIgnored()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        var result = CreateResult(
            ActionStatus.Failed,
            ActionFailureKind.SuppressedByRepeatGuard,
            "The request was suppressed by the repeat guard.");

        Assert.False(ActionNotificationPresenter.ShouldNotify(result));

        presenter.OnCompleted(CreateCompleted(result));
        Assert.Empty(sink.Messages);
    }

    [Fact]
    public void FailedResult_IsReportedWithCleanTitleAndStatusLine()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        presenter.OnCompleted(CreateCompleted(
            CreateResult(ActionStatus.Failed, null, "Action 'mic.off' is not available.") with
            {
                Mechanism = "not-implemented",
            }));

        var message = Assert.Single(sink.Messages);
        Assert.Equal("Action unavailable", message.Title);
        Assert.Equal("Status: Failed\nAction 'mic.off' is not available.", message.Message);
    }

    [Fact]
    public void MicSuccess_FormatsMinimalReadableBalloon()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        var result = CreateResult(ActionStatus.Ok, null, "MIC off (endpoint-mute)") with
        {
            VerifiedState = "muted 2/2 endpoint(s)",
        };

        presenter.OnCompleted(CreateCompleted(result));

        var message = Assert.Single(sink.Messages);
        Assert.Equal("Mic muted", message.Title);
        Assert.Equal("Status: Success\n2/2 endpoints muted", message.Message);
    }

    [Fact]
    public void PartialResult_ReportsCleanStatusAndFailureBreakdown()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        var result = CreateResult(ActionStatus.Partial, null, "Only one endpoint changed") with
        {
            VerifiedState = "mixed",
            Items = new[]
            {
                new ActionItemResult { ItemId = "a", Status = ActionStatus.Ok, VerifiedState = "off" },
                new ActionItemResult { ItemId = "b", Status = ActionStatus.Failed },
            },
        };

        presenter.OnCompleted(CreateCompleted(result));

        var message = Assert.Single(sink.Messages);
        Assert.Equal("Mic partial", message.Title);
        Assert.StartsWith("Status: Partial\n", message.Message, StringComparison.Ordinal);
        Assert.Contains("1/2 ok", message.Message, StringComparison.Ordinal);
        Assert.Contains("Failed:", message.Message, StringComparison.Ordinal);
        Assert.Contains("b (Failed)", message.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TimedOutWifiAction_FormatsMinimalFailureWithoutRawTags()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        var result = CreateResult(
            ActionStatus.Failed,
            ActionFailureKind.TimedOut,
            "WIFI off (device-disable): Adapter timed out") with
        {
            ActionId = "wifi.off",
            DeviceKey = "wifi",
            Mechanism = "device-disable",
            VerifiedState = "enabled",
        };

        presenter.OnCompleted(CreateCompleted(result));

        var message = Assert.Single(sink.Messages);
        Assert.Equal("WiFi timed out", message.Title);
        Assert.Equal("Status: Timed out\nAdapter timed out", message.Message);
    }

    [Fact]
    public void CameraOff_StripsHandlerPrefixAndPluralizesDeviceNoun()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        var result = CreateResult(
            ActionStatus.Ok,
            null,
            "CAMERA off (device-disable): 1 disabled.") with
        {
            ActionId = "camera.off",
            DeviceKey = "camera",
            Mechanism = "device-disable",
            VerifiedState = "1 disabled",
        };

        presenter.OnCompleted(CreateCompleted(result));

        var message = Assert.Single(sink.Messages);
        Assert.Equal("Camera off", message.Title);
        Assert.Equal("Status: Success\n1 camera disabled", message.Message);
    }

    [Fact]
    public void PanicAll_RoutesThroughPanicNotificationFormatter()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        var okResult = new ActionResult
        {
            ActionId = "panic.all",
            DeviceKey = "panic",
            Layer = ActionLayer.L2Device,
            Status = ActionStatus.Ok,
            Mechanism = "panic-composite",
            Duration = TimeSpan.FromMilliseconds(45),
            VerifiedState = "2/2 off",
            Items = new[]
            {
                new ActionItemResult { ItemId = "mic.off", Status = ActionStatus.Ok, VerifiedState = "muted" },
                new ActionItemResult { ItemId = "camera.off", Status = ActionStatus.Ok, VerifiedState = "1 disabled" },
            },
        };

        var partialResult = okResult with
        {
            Status = ActionStatus.Partial,
            VerifiedState = "1/2 off, 1 failed",
            Items = new[]
            {
                new ActionItemResult { ItemId = "mic.off", Status = ActionStatus.Ok, VerifiedState = "muted" },
                new ActionItemResult { ItemId = "wifi.off", Status = ActionStatus.Failed, Message = "service unavailable" },
            },
        };

        var timedOutResult = okResult with
        {
            Status = ActionStatus.Failed,
            Failure = ActionFailureKind.TimedOut,
            VerifiedState = "0/1 off, 1 failed",
            Items = new[]
            {
                new ActionItemResult { ItemId = "ethernet.off", Status = ActionStatus.Failed, Message = "Timed out after 15s" },
            },
        };

        presenter.OnCompleted(CreateCompleted(okResult));
        presenter.OnCompleted(CreateCompleted(partialResult));
        presenter.OnCompleted(CreateCompleted(timedOutResult));

        Assert.Equal(3, sink.Messages.Count);

        Assert.Equal("Lockdown: All off", sink.Messages[0].Title);
        Assert.Equal("Status: Success\nAll off (2/2): Mic, Camera.", sink.Messages[0].Message);

        Assert.Equal("Lockdown: Partial off", sink.Messages[1].Title);
        Assert.StartsWith("Status: Partial\n", sink.Messages[1].Message, StringComparison.Ordinal);
        Assert.Contains("1/2 off [Mic]", sink.Messages[1].Message, StringComparison.Ordinal);
        Assert.Contains("Issues: WiFi (service unavailable)", sink.Messages[1].Message, StringComparison.Ordinal);

        Assert.Equal("Lockdown: Timed out", sink.Messages[2].Title);
        Assert.StartsWith("Status: Timed out\n", sink.Messages[2].Message, StringComparison.Ordinal);
        Assert.Contains("Issues: Ethernet (Timed out after 15s)", sink.Messages[2].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PanicMemberCompletions_AreSuppressedToPreventBalloonStorm()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        var memberCompleted = CreateCompleted(CreateResult(ActionStatus.Ok, null, "Microphone muted") with
        {
            VerifiedState = "muted",
        }) with
        {
            Trigger = AppHost.PanicTrigger,
        };

        Assert.False(ActionNotificationPresenter.ShouldNotify(memberCompleted));

        presenter.OnCompleted(memberCompleted);
        Assert.Empty(sink.Messages);
    }

    [Fact]
    public void PanicRestore_FormatsUnpanicTitlesAndMessage()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        var okResult = new ActionResult
        {
            ActionId = "panic.restore",
            DeviceKey = "panic",
            Layer = ActionLayer.L2Device,
            Status = ActionStatus.Ok,
            Mechanism = "recovery-restore",
            Duration = TimeSpan.FromMilliseconds(20),
            VerifiedState = "restored 2",
            Message = "Restored 2 change(s); nothing is left to restore.",
        };

        var partialResult = okResult with
        {
            Status = ActionStatus.Partial,
            VerifiedState = "restored 1, remaining 1",
            Message = "Restored 1, failed 1, still recorded 1.",
        };

        var failedResult = okResult with
        {
            Status = ActionStatus.Failed,
            VerifiedState = null,
            Message = "The Device Control service did not answer.",
        };

        var fallbackResult = okResult with
        {
            Status = ActionStatus.Failed,
            VerifiedState = null,
            Message = "   ",
        };

        presenter.OnCompleted(CreateCompleted(okResult));
        presenter.OnCompleted(CreateCompleted(partialResult));
        presenter.OnCompleted(CreateCompleted(failedResult));
        presenter.OnCompleted(CreateCompleted(fallbackResult));

        Assert.Equal(4, sink.Messages.Count);

        Assert.Equal("Lockdown: Restored", sink.Messages[0].Title);
        Assert.Equal("Status: Success\nRestored 2 change(s); nothing is left to restore.", sink.Messages[0].Message);

        Assert.Equal("Lockdown: Partial restore", sink.Messages[1].Title);
        Assert.Equal("Status: Partial\nRestored 1, failed 1, still recorded 1.", sink.Messages[1].Message);

        Assert.Equal("Lockdown: Restore failed", sink.Messages[2].Title);
        Assert.Equal("Status: Failed\nThe Device Control service did not answer.", sink.Messages[2].Message);

        Assert.Equal("Lockdown: Restore failed", sink.Messages[3].Title);
        Assert.Equal("Status: Failed\nRestore complete.", sink.Messages[3].Message);
    }

    [Fact]
    public void ScreenActionWithImageFallbackWarning_UsesWarningTitleAndIncludesDetail()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        var result = new ActionResult
        {
            ActionId = "screen.toggle",
            DeviceKey = "screen",
            Layer = ActionLayer.UserSession,
            Status = ActionStatus.Ok,
            Mechanism = "privacy-curtain",
            Duration = TimeSpan.FromMilliseconds(12),
            VerifiedState = "off",
            Message = "Privacy curtain covering 1 display (black fallback — custom image failed to load: Missing file.)",
            Detail = "Missing file.",
        };

        presenter.OnCompleted(CreateCompleted(result));

        var message = Assert.Single(sink.Messages);
        Assert.Equal("Privacy Curtain warning", message.Title);
        Assert.StartsWith("Status: Warning\n", message.Message, StringComparison.Ordinal);
        Assert.Contains("black fallback", message.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Missing file.", message.Message, StringComparison.Ordinal);
    }

    private static ActionCompleted CreateCompleted(ActionResult result) =>
        new()
        {
            Timestamp = DateTimeOffset.UtcNow,
            ActionId = result.ActionId,
            DeviceKey = result.DeviceKey,
            Trigger = "hotkey",
            Layer = result.Layer,
            Duration = result.Duration,
            Result = result,
        };

    private static ActionResult CreateResult(
        ActionStatus status,
        ActionFailureKind? failure,
        string? message) =>
        new()
        {
            ActionId = "mic.off",
            DeviceKey = "mic",
            Layer = ActionLayer.L2Device,
            Status = status,
            Mechanism = "test",
            Duration = TimeSpan.FromMilliseconds(5),
            Message = message,
            Failure = failure,
        };
}
