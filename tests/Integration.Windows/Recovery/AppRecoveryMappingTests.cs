using DeviceControl.App.Windows.Recovery;
using DeviceControl.Core.Actions;
using Xunit;

namespace DeviceControl.Integration.Windows.Recovery;

/// <summary>
/// The app-side mapping from a completed action to "the service must undo this". It reads the
/// per-item prior state, never the requested action, so a repeat that changed nothing does not
/// record a change.
/// </summary>
public sealed class AppRecoveryMappingTests
{
    private static ActionCompleted Completed(
        string actionId,
        ActionStatus status,
        params ActionItemResult[] items) =>
        new()
        {
            Timestamp = DateTimeOffset.UnixEpoch,
            ActionId = actionId,
            DeviceKey = "mic",
            Trigger = "hotkey",
            Layer = ActionLayer.UserSession,
            Duration = TimeSpan.Zero,
            Result = new ActionResult
            {
                ActionId = actionId,
                DeviceKey = "mic",
                Layer = ActionLayer.UserSession,
                Status = status,
                Mechanism = "endpoint-mute",
                Duration = TimeSpan.Zero,
                Items = items,
            },
        };

    private static ActionItemResult Item(
        ActionStatus status,
        string? prior,
        string? verified,
        string id = "endpoint") =>
        new()
        {
            ItemId = id,
            Status = status,
            PriorState = prior,
            VerifiedState = verified,
        };

    [Fact]
    public void OffThatMutedAnOpenEndpoint_RecordsTheRestore()
    {
        var completed = Completed(
            "mic.off",
            ActionStatus.Ok,
            Item(ActionStatus.Ok, "unmuted", "muted"));

        Assert.True(AppRecoveryReporter.TryBuildChange(completed, out var change));
        Assert.True(change.RestoreRequired);
        Assert.Equal("mic", change.Mechanism);
        Assert.Equal("unmuted", change.PriorState);
    }

    [Fact]
    public void OffOnAnAlreadyMutedEndpoint_RecordsNothing()
    {
        var completed = Completed(
            "mic.off",
            ActionStatus.Ok,
            Item(ActionStatus.Ok, "muted", "muted"));

        Assert.False(AppRecoveryReporter.TryBuildChange(completed, out _));
    }

    [Fact]
    public void OffWithNoActiveEndpoint_StillRecordsForTheOffStateGuard()
    {
        var completed = Completed("mic.off", ActionStatus.Ok);

        Assert.True(AppRecoveryReporter.TryBuildChange(completed, out var change));
        Assert.True(change.RestoreRequired);
    }

    [Fact]
    public void OnThatUnmutedEverything_ForgetsTheRecord()
    {
        var completed = Completed(
            "mic.on",
            ActionStatus.Ok,
            Item(ActionStatus.Ok, "muted", "unmuted"));

        Assert.True(AppRecoveryReporter.TryBuildChange(completed, out var change));
        Assert.False(change.RestoreRequired);
    }

    [Fact]
    public void OnThatLeftAnEndpointMuted_KeepsTheRecordForARetry()
    {
        var completed = Completed(
            "mic.on",
            ActionStatus.Partial,
            Item(ActionStatus.Ok, "muted", "unmuted", "left"),
            Item(ActionStatus.Failed, "muted", "muted", "right"));

        Assert.False(AppRecoveryReporter.TryBuildChange(completed, out _));
    }

    [Fact]
    public void ToggleThatMuted_Records()
    {
        var completed = Completed(
            "mic.toggle",
            ActionStatus.Ok,
            Item(ActionStatus.Ok, "unmuted", "muted"));

        Assert.True(AppRecoveryReporter.TryBuildChange(completed, out var change));
        Assert.True(change.RestoreRequired);
    }

    [Fact]
    public void ToggleThatUnmuted_Forgets()
    {
        var completed = Completed(
            "mic.toggle",
            ActionStatus.Ok,
            Item(ActionStatus.Ok, "muted", "unmuted"));

        Assert.True(AppRecoveryReporter.TryBuildChange(completed, out var change));
        Assert.False(change.RestoreRequired);
    }

    [Fact]
    public void AFailedAction_ChangesNothing()
    {
        var completed = Completed(
            "mic.off",
            ActionStatus.Failed,
            Item(ActionStatus.Failed, "unmuted", "unmuted"));

        Assert.False(AppRecoveryReporter.TryBuildChange(completed, out _));
    }

    [Fact]
    public void AnUnrelatedAction_ChangesNothing()
    {
        var completed = Completed(
            "camera.off",
            ActionStatus.Ok,
            Item(ActionStatus.Ok, "unmuted", "muted"));

        Assert.False(AppRecoveryReporter.TryBuildChange(completed, out _));
    }
}
