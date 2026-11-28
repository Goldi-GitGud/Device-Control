using DeviceControl.Core.Actions;
using DeviceControl.Core.Logging;
using Xunit;

namespace DeviceControl.Core.Tests.Logging;

public sealed class ActionLogObserverTests
{
    [Theory]
    [InlineData(ActionStatus.Ok, LogLevel.Information)]
    [InlineData(ActionStatus.Partial, LogLevel.Warning)]
    [InlineData(ActionStatus.Failed, LogLevel.Error)]
    public void LevelFollowsTheResultStatus(ActionStatus status, LogLevel expected)
    {
        var completed = Completed(status);

        Assert.Equal(expected, ActionLogObserver.LevelFor(completed.Result));
        Assert.Equal(expected, ActionLogObserver.CreateEntry(completed).Level);
    }

    [Fact]
    public void SuppressedRepeatIsDebugNotError()
    {
        var completed = Completed(ActionStatus.Failed, ActionFailureKind.SuppressedByRepeatGuard);

        var entry = ActionLogObserver.CreateEntry(completed);

        Assert.Equal(LogLevel.Debug, entry.Level);
        Assert.Equal("Failed", entry.Result);
        Assert.Equal("SuppressedByRepeatGuard", entry.Failure);
    }

    [Fact]
    public void EntryCarriesTheDispatcherFieldsVerbatim()
    {
        var completed = new ActionCompleted
        {
            Timestamp = new DateTimeOffset(2026, 10, 28, 12, 34, 56, TimeSpan.Zero),
            ActionId = "camera.off",
            DeviceKey = "camera",
            Trigger = "hotkey",
            Layer = ActionLayer.L2Device,
            Duration = TimeSpan.FromMilliseconds(358),
            Result = new ActionResult
            {
                ActionId = "camera.off",
                DeviceKey = "camera",
                Layer = ActionLayer.L2Device,
                Status = ActionStatus.Ok,
                Mechanism = "device-disable",
                Duration = TimeSpan.FromMilliseconds(358),
                VerifiedState = "off",
                Message = "Camera disabled",
            },
        };

        var entry = ActionLogObserver.CreateEntry(completed);

        Assert.Equal(completed.Timestamp, entry.Timestamp);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal("action", entry.Event);
        Assert.Equal("camera.off", entry.ActionId);
        Assert.Equal("camera", entry.DeviceKey);
        Assert.Equal("hotkey", entry.Trigger);
        Assert.Equal("L2Device", entry.Layer);
        Assert.Equal(358, entry.DurationMs);
        Assert.Equal("Ok", entry.Result);
        Assert.Equal("device-disable", entry.Mechanism);
        Assert.Equal("Camera disabled", entry.Message);
        Assert.Null(entry.Failure);
        Assert.Null(entry.Detail);
    }

    [Fact]
    public void FailureDetailIsKeptSoTheLogNamesTheEndpointThatFailed()
    {
        var completed = new ActionCompleted
        {
            Timestamp = LogEntries.FixedTimestamp,
            ActionId = "mic.off",
            DeviceKey = "mic",
            Trigger = "hotkey",
            Layer = ActionLayer.L1OperatingSystem,
            Duration = TimeSpan.FromMilliseconds(9),
            Result = new ActionResult
            {
                ActionId = "mic.off",
                DeviceKey = "mic",
                Layer = ActionLayer.L1OperatingSystem,
                Status = ActionStatus.Partial,
                Mechanism = "endpoint-mute",
                Duration = TimeSpan.FromMilliseconds(9),
                Message = "MIC off (endpoint-mute): 1 of 2 endpoint(s) failed.",
                Detail = "{0.0.1.abc}: requested muted, read back unmuted",
            },
        };

        var entry = ActionLogObserver.CreateEntry(completed);

        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal("{0.0.1.abc}: requested muted, read back unmuted", entry.Detail);

        using var document = System.Text.Json.JsonDocument.Parse(LogJson.Serialize(entry));
        Assert.Equal(
            "{0.0.1.abc}: requested muted, read back unmuted",
            document.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public void ObserverWritesThroughTheLogger()
    {
        var sink = new RecordingLogSink();
        var logger = new StructuredLogger(sink, LogLevel.Information);
        var observer = new ActionLogObserver(logger);

        observer.OnCompleted(Completed(ActionStatus.Partial));

        var entry = Assert.Single(sink.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal("mic.off", entry.ActionId);
        Assert.Equal("Partial", entry.Result);
        Assert.Equal("L1OperatingSystem", entry.Layer);
        Assert.Equal(1.5, entry.DurationMs);
    }

    [Fact]
    public void SuppressedRepeatIsDroppedByAWarnAndAboveFilter()
    {
        var sink = new RecordingLogSink();
        var logger = new StructuredLogger(sink, LogLevel.Warning);
        var observer = new ActionLogObserver(logger);

        observer.OnCompleted(Completed(ActionStatus.Failed, ActionFailureKind.SuppressedByRepeatGuard));

        Assert.Empty(sink.Entries);
    }

    private static ActionCompleted Completed(
        ActionStatus status,
        ActionFailureKind? failure = null)
    {
        var duration = TimeSpan.FromMilliseconds(1.5);
        return new ActionCompleted
        {
            Timestamp = LogEntries.FixedTimestamp,
            ActionId = "mic.off",
            DeviceKey = "mic",
            Trigger = "hotkey",
            Layer = ActionLayer.L1OperatingSystem,
            Duration = duration,
            Result = new ActionResult
            {
                ActionId = "mic.off",
                DeviceKey = "mic",
                Layer = ActionLayer.L1OperatingSystem,
                Status = status,
                Mechanism = "endpoint-mute",
                Duration = duration,
                Message = "Microphone muted",
                Failure = failure,
            },
        };
    }
}
