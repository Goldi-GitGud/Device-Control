using DeviceControl.App.Windows.Actions;
using DeviceControl.App.Windows.Actions.Network;
using DeviceControl.Core.Actions;
using Xunit;

namespace DeviceControl.Integration.Windows.Network.App;

/// <summary>
/// Unit tests for <see cref="NetworkActionHandler"/> over a fake
/// <see cref="IPrivilegedActionChannel"/>.
/// </summary>
public sealed class NetworkActionHandlerTests
{
    private static ActionContext Context(string actionId, string trigger = "hotkey") => new()
    {
        ActionId = actionId,
        DeviceKey = actionId.StartsWith("ethernet.", StringComparison.Ordinal) ? "ethernet" : "wifi",
        Layer = ActionLayer.L2Device,
        Trigger = trigger,
    };

    [Fact]
    public void Constructor_NullChannel_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new NetworkActionHandler(null!));
    }

    [Fact]
    public void ConstantsAndActionIds_MatchExpectedContract()
    {
        Assert.Equal("device-disable", NetworkActionHandler.MechanismName);
        Assert.Equal("wifi.off", NetworkActionHandler.WifiOffActionId);
        Assert.Equal("wifi.on", NetworkActionHandler.WifiOnActionId);
        Assert.Equal("wifi.toggle", NetworkActionHandler.WifiToggleActionId);
        Assert.Equal("ethernet.off", NetworkActionHandler.EthernetOffActionId);
        Assert.Equal("ethernet.on", NetworkActionHandler.EthernetOnActionId);
        Assert.Equal("ethernet.toggle", NetworkActionHandler.EthernetToggleActionId);

        Assert.Equal(
            new[]
            {
                "wifi.off",
                "wifi.on",
                "wifi.toggle",
                "ethernet.off",
                "ethernet.on",
                "ethernet.toggle",
            },
            NetworkActionHandler.ActionIds);

        var channel = new FakePrivilegedActionChannel();
        var handler = new NetworkActionHandler(channel);
        Assert.Equal(NetworkActionHandler.MechanismName, handler.Mechanism);
    }

    [Theory]
    [InlineData("wifi.off")]
    [InlineData("wifi.on")]
    [InlineData("wifi.toggle")]
    [InlineData("ethernet.off")]
    [InlineData("ethernet.on")]
    [InlineData("ethernet.toggle")]
    public async Task HandlesAndForwards_AllSixNetworkActionIds(string actionId)
    {
        Assert.True(NetworkActionHandler.Handles(actionId));

        var expected = ActionHandlerResult.Ok("disabled", actionId + " ok");
        var channel = new FakePrivilegedActionChannel { NextResult = expected };
        var handler = new NetworkActionHandler(channel);

        var result = await handler.ExecuteAsync(Context(actionId, "tray"), CancellationToken.None);

        Assert.Same(expected, result);
        var call = Assert.Single(channel.Calls);
        Assert.Equal(actionId, call.ActionId);
        Assert.Equal("tray", call.Trigger);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("camera.off")]
    [InlineData("mic.off")]
    [InlineData("bluetooth.off")]
    [InlineData("panic.all")]
    [InlineData("wifi.status")]
    [InlineData("WIFI.OFF")]
    [InlineData("ethernet.reset")]
    [InlineData("custom.action")]
    public void Handles_NonNetworkIds_ReturnsFalse(string? actionId)
    {
        Assert.False(NetworkActionHandler.Handles(actionId));
    }

    [Theory]
    [InlineData("camera.off")]
    [InlineData("mic.off")]
    [InlineData("bluetooth.off")]
    [InlineData("panic.all")]
    [InlineData("custom.action")]
    public async Task ExecuteAsync_NonNetworkId_ReturnsFailedWithoutCallingChannel(string actionId)
    {
        var channel = new FakePrivilegedActionChannel();
        var handler = new NetworkActionHandler(channel);

        var result = await handler.ExecuteAsync(Context(actionId), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Null(result.VerifiedState);
        Assert.Contains("not handled", result.Message);
        Assert.Contains(NetworkActionHandler.MechanismName, result.Message);
        Assert.Empty(channel.Calls);
    }

    [Fact]
    public async Task ExecuteAsync_NullContext_ThrowsArgumentNullException()
    {
        var handler = new NetworkActionHandler(new FakePrivilegedActionChannel());

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => handler.ExecuteAsync(null!, CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task ExecuteAsync_OkResult_PreservesAllFieldsAndItems()
    {
        var expected = new ActionHandlerResult
        {
            Status = ActionStatus.Ok,
            VerifiedState = "1 disabled",
            Message = "WIFI off (device-disable): 1 disabled.",
            Detail = "Adapter Intel Wi-Fi 6E AX211 disabled and verified via CfgMgr32.",
            Items =
            [
                new ActionItemResult
                {
                    ItemId = @"PCI\VEN_8086&DEV_51F0\1",
                    Status = ActionStatus.Ok,
                    PriorState = "enabled",
                    VerifiedState = "disabled",
                    Message = "disabled",
                    Detail = "CfgMgr32 DN_DISABLEABLE->DN_DISABLED",
                },
            ],
        };

        var channel = new FakePrivilegedActionChannel { NextResult = expected };
        var handler = new NetworkActionHandler(channel);

        var result = await handler.ExecuteAsync(Context("wifi.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(expected.VerifiedState, result.VerifiedState);
        Assert.Equal(expected.Message, result.Message);
        Assert.Equal(expected.Detail, result.Detail);
        var item = Assert.Single(result.Items);
        Assert.Equal(@"PCI\VEN_8086&DEV_51F0\1", item.ItemId);
        Assert.Equal(ActionStatus.Ok, item.Status);
        Assert.Equal("enabled", item.PriorState);
        Assert.Equal("disabled", item.VerifiedState);
        Assert.Equal("disabled", item.Message);
        Assert.Equal("CfgMgr32 DN_DISABLEABLE->DN_DISABLED", item.Detail);
    }

    [Fact]
    public async Task ExecuteAsync_PartialResult_PreservesStatusAndItemOutcomes()
    {
        var expected = ActionHandlerResult.Partial(
            "1 disabled, 1 failed",
            [
                new ActionItemResult
                {
                    ItemId = @"PCI\VEN_8086&DEV_15F3\A",
                    Status = ActionStatus.Ok,
                    VerifiedState = "disabled",
                    Message = "disabled",
                },
                new ActionItemResult
                {
                    ItemId = @"PCI\VEN_10EC&DEV_8168\B",
                    Status = ActionStatus.Failed,
                    VerifiedState = "enabled",
                    Message = "disable failed",
                    Detail = "pnputil exit code 5",
                },
            ],
            message: "ETHERNET off (device-disable): partial (1 disabled, 1 failed).",
            detail: "One adapter remained enabled.");

        var channel = new FakePrivilegedActionChannel { NextResult = expected };
        var handler = new NetworkActionHandler(channel);

        var result = await handler.ExecuteAsync(Context("ethernet.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.Equal("1 disabled, 1 failed", result.VerifiedState);
        Assert.Equal(expected.Message, result.Message);
        Assert.Equal(expected.Detail, result.Detail);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(ActionStatus.Ok, result.Items[0].Status);
        Assert.Equal(ActionStatus.Failed, result.Items[1].Status);
        Assert.Equal("pnputil exit code 5", result.Items[1].Detail);
    }

    [Fact]
    public async Task ExecuteAsync_FailedResult_PreservesMessageDetailAndVerifiedState()
    {
        var expected = ActionHandlerResult.Failed(
            "ETHERNET on (device-disable): adapter stayed disabled.",
            "CfgMgr32 reported DN_HAS_PROBLEM.",
            verifiedState: "disabled");

        var channel = new FakePrivilegedActionChannel { NextResult = expected };
        var handler = new NetworkActionHandler(channel);

        var result = await handler.ExecuteAsync(Context("ethernet.on"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal("disabled", result.VerifiedState);
        Assert.Equal(expected.Message, result.Message);
        Assert.Equal(expected.Detail, result.Detail);
    }

    [Fact]
    public async Task ExecuteAsync_SoleConnectionWarning_PreservesMessageDetailAndItems()
    {
        var expected = new ActionHandlerResult
        {
            Status = ActionStatus.Ok,
            VerifiedState = "1 disabled",
            Message = "WIFI off (device-disable): 1 disabled. Warning: sole active network connection was disabled.",
            Detail = "network.sole_connection_cut: Wi-Fi was the only active network family; state recorded for restore.",
            Items =
            [
                new ActionItemResult
                {
                    ItemId = @"PCI\VEN_8086&DEV_51F0\1",
                    Status = ActionStatus.Ok,
                    VerifiedState = "disabled",
                    Message = "disabled (sole active connection)",
                    Detail = "Sole active connection warning preserved.",
                },
            ],
        };

        var channel = new FakePrivilegedActionChannel { NextResult = expected };
        var handler = new NetworkActionHandler(channel);

        var result = await handler.ExecuteAsync(Context("wifi.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("1 disabled", result.VerifiedState);
        Assert.Contains("sole active network connection", result.Message);
        Assert.Contains("network.sole_connection_cut", result.Detail);
        var item = Assert.Single(result.Items);
        Assert.Equal("disabled (sole active connection)", item.Message);
        Assert.Equal("Sole active connection warning preserved.", item.Detail);
    }

    [Fact]
    public async Task ExecuteAsync_UnavailableService_PreservesFailedResult()
    {
        var expected = ActionHandlerResult.Failed(
            "wifi.off could not reach the service: Pipe connect timed out.",
            "ConnectTimeout");

        var channel = new FakePrivilegedActionChannel { NextResult = expected };
        var handler = new NetworkActionHandler(channel);

        var result = await handler.ExecuteAsync(Context("wifi.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Null(result.VerifiedState);
        Assert.Contains("could not reach the service", result.Message);
        Assert.Equal("ConnectTimeout", result.Detail);
        Assert.Single(channel.Calls);
    }

    [Fact]
    public async Task ExecuteAsync_ChannelTimeoutResult_PreservesTimedOutFailure()
    {
        var expected = ActionHandlerResult.Failed(
            "ethernet.toggle could not reach the service: Request timed out.",
            "RequestTimeout");

        var channel = new FakePrivilegedActionChannel { NextResult = expected };
        var handler = new NetworkActionHandler(channel);

        var result = await handler.ExecuteAsync(Context("ethernet.toggle"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Null(result.VerifiedState);
        Assert.Contains("timed out", result.Message);
        Assert.Equal("RequestTimeout", result.Detail);
    }

    [Fact]
    public async Task ExecuteAsync_PreCancelledToken_ThrowsBeforeCallingChannel()
    {
        var channel = new FakePrivilegedActionChannel();
        var handler = new NetworkActionHandler(channel);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => handler.ExecuteAsync(Context("wifi.off"), cts.Token).AsTask());

        Assert.Empty(channel.Calls);
    }

    [Fact]
    public async Task ExecuteAsync_CancellationWhileChannelPending_PropagatesTokenAndCancels()
    {
        var channelStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var channel = new FakePrivilegedActionChannel
        {
            Handler = async (_, _, ct) =>
            {
                channelStarted.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return ActionHandlerResult.Ok("unreachable");
            },
        };

        var handler = new NetworkActionHandler(channel);
        using var cts = new CancellationTokenSource();

        var executeTask = handler.ExecuteAsync(Context("wifi.toggle"), cts.Token).AsTask();
        await channelStarted.Task;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executeTask);
        var call = Assert.Single(channel.Calls);
        Assert.Equal(cts.Token, call.CancellationToken);
        Assert.True(call.CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task ExecuteAsync_TimeoutCancellationToken_PropagatesOperationCanceledException()
    {
        var channel = new FakePrivilegedActionChannel
        {
            Handler = async (_, _, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return ActionHandlerResult.Ok("unreachable");
            },
        };

        var handler = new NetworkActionHandler(channel);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(25));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => handler.ExecuteAsync(Context("ethernet.on"), cts.Token).AsTask());
    }

    private sealed class FakePrivilegedActionChannel : IPrivilegedActionChannel
    {
        public List<(string ActionId, string Trigger, CancellationToken CancellationToken)> Calls { get; } = [];

        public ActionHandlerResult NextResult { get; set; } = ActionHandlerResult.Ok("disabled");

        public Func<string, string, CancellationToken, ValueTask<ActionHandlerResult>>? Handler { get; set; }

        public ValueTask<ActionHandlerResult> ExecuteAsync(
            string actionId,
            string trigger,
            CancellationToken cancellationToken)
        {
            Calls.Add((actionId, trigger, cancellationToken));

            if (Handler is not null)
            {
                return Handler(actionId, trigger, cancellationToken);
            }

            return ValueTask.FromResult(NextResult);
        }
    }
}
