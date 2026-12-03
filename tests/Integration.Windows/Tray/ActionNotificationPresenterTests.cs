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
    public void FailedResult_IsReportedWithItsMessage()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        presenter.OnCompleted(CreateCompleted(
            CreateResult(ActionStatus.Failed, null, "Action 'mic.off' is not available in this build (M3).")));

        var message = Assert.Single(sink.Messages);
        Assert.Contains("mic.off", message.Title, StringComparison.Ordinal);
        Assert.Contains("not available in this build (M3)", message.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Success_IsReportedWithTheVerifiedState()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        var result = CreateResult(ActionStatus.Ok, null, "Microphone muted") with
        {
            VerifiedState = "muted",
        };

        presenter.OnCompleted(CreateCompleted(result));

        var message = Assert.Single(sink.Messages);
        Assert.Contains("Microphone muted", message.Message, StringComparison.Ordinal);
        Assert.Contains("muted", message.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PartialResult_ReportsTheItemCounts()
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
        Assert.Contains("1/2 ok", message.Message, StringComparison.Ordinal);
        Assert.Contains("failed:", message.Message, StringComparison.Ordinal);
        Assert.Contains("b (Failed)", message.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NonPanicAction_IncludesMechanismAndFailureKind()
    {
        var sink = new RecordingNotificationSink();
        var presenter = new ActionNotificationPresenter(sink);

        var result = CreateResult(
            ActionStatus.Failed,
            ActionFailureKind.TimedOut,
            "Adapter timed out") with
        {
            ActionId = "wifi.off",
            DeviceKey = "wifi",
            Mechanism = "device-disable",
            VerifiedState = "enabled",
        };

        presenter.OnCompleted(CreateCompleted(result));

        var message = Assert.Single(sink.Messages);
        Assert.Equal("Device Control - wifi.off", message.Title);
        Assert.Contains("[device-disable]", message.Message, StringComparison.Ordinal);
        Assert.Contains("TimedOut", message.Message, StringComparison.Ordinal);
        Assert.Contains("state: enabled", message.Message, StringComparison.Ordinal);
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
        Assert.Equal("All off (2/2): Mic, Camera.", sink.Messages[0].Message);

        Assert.Equal("Lockdown: Partial off", sink.Messages[1].Title);
        Assert.Contains("1/2 off [Mic]", sink.Messages[1].Message, StringComparison.Ordinal);
        Assert.Contains("Issues: WiFi (service unavailable)", sink.Messages[1].Message, StringComparison.Ordinal);

        Assert.Equal("Lockdown: Timed out", sink.Messages[2].Title);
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
        Assert.Equal("Restored 2 change(s); nothing is left to restore.", sink.Messages[0].Message);

        Assert.Equal("Lockdown: Partial restore", sink.Messages[1].Title);
        Assert.Equal("Restored 1, failed 1, still recorded 1.", sink.Messages[1].Message);

        Assert.Equal("Lockdown: Restore failed", sink.Messages[2].Title);
        Assert.Equal("The Device Control service did not answer.", sink.Messages[2].Message);

        Assert.Equal("Lockdown: Restore failed", sink.Messages[3].Title);
        Assert.Contains("panic.restore", sink.Messages[3].Message, StringComparison.Ordinal);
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
        Assert.Equal("Device Control - Privacy Curtain warning", message.Title);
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
