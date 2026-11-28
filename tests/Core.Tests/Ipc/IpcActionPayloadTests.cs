using System.Text.Json;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using Xunit;

namespace DeviceControl.Core.Tests.Ipc;

/// <summary>
/// The <c>action</c> contract is the privileged side's only execution entry point, so its
/// payload rules are pinned: an id from the device catalog, a token trigger, and nothing that
/// could name a target.
/// </summary>
public sealed class IpcActionPayloadTests
{
    private static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Action_RoundTripsThroughTheStrictReader()
    {
        var payload = new IpcActionPayload { ActionId = "camera.off", Trigger = "hotkey" };

        var element = JsonSerializer.SerializeToElement(payload, IpcJson.Options);

        Assert.True(IpcPayload.TryRead(element, out IpcActionPayload? read, out var problem));
        Assert.Null(problem);
        Assert.Equal(payload, read);
    }

    [Fact]
    public void Action_RejectsAMissingTrigger()
    {
        var element = Element("{\"actionId\":\"camera.off\"}");

        Assert.False(IpcPayload.TryRead(element, out IpcActionPayload? read, out var problem));
        Assert.Null(read);
        Assert.Contains("trigger", problem!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Action_RejectsATargetItMustNeverAccept()
    {
        // The whole point of the operation is that a caller cannot point the privileged side at
        // hardware it chose. An instance id on the wire is a contract violation, not a field to
        // ignore.
        var element = Element(
            "{\"actionId\":\"camera.off\",\"trigger\":\"hotkey\","
            + "\"deviceInstanceId\":\"USB\\\\VID_1234&PID_5678\\\\7&1&0\"}");

        Assert.False(IpcPayload.TryRead(element, out IpcActionPayload? read, out var problem));
        Assert.Null(read);
        Assert.NotNull(problem);
    }

    [Fact]
    public void Action_RejectsADuplicateMember()
    {
        var element = Element(
            "{\"actionId\":\"camera.off\",\"actionId\":\"camera.on\",\"trigger\":\"hotkey\"}");

        Assert.False(IpcPayload.TryRead(element, out IpcActionPayload? read, out var problem));
        Assert.Null(read);
        Assert.NotNull(problem);
    }

    [Fact]
    public void Action_RejectsANonStringActionId()
    {
        var element = Element("{\"actionId\":42,\"trigger\":\"hotkey\"}");

        Assert.False(IpcPayload.TryRead(element, out IpcActionPayload? read, out var problem));
        Assert.Null(read);
        Assert.NotNull(problem);
    }

    [Theory]
    [InlineData("camera.off", true)]
    [InlineData("camera.on", true)]
    [InlineData("camera.toggle", true)]
    [InlineData("wifi.toggle", true)]
    [InlineData("ethernet.off", true)]
    [InlineData("mic.off", true)]
    [InlineData("panic.all", false)]
    [InlineData("my.custom", false)]
    [InlineData("camera", false)]
    [InlineData("CAMERA.OFF", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsExecutableActionId_AcceptsOnlyTheBuiltInDeviceCatalog(string? actionId, bool expected)
    {
        Assert.Equal(expected, IpcActionRules.IsExecutableActionId(actionId));
    }

    [Theory]
    [InlineData("hotkey", true)]
    [InlineData("tray", true)]
    [InlineData("panic", true)]
    [InlineData("app-start", true)]
    [InlineData("recovery", true)]
    [InlineData("cli", true)]
    [InlineData("Hotkey", false)]
    [InlineData("two words", false)]
    [InlineData("hot_key", false)]
    [InlineData("-hotkey", false)]
    [InlineData("hotkey-", false)]
    [InlineData("hot--key", false)]
    [InlineData("1hotkey", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsWellFormedTrigger_AcceptsOnlyLogTokens(string? trigger, bool expected)
    {
        Assert.Equal(expected, IpcActionRules.IsWellFormedTrigger(trigger));
    }

    [Fact]
    public void IsWellFormedTrigger_RejectsATriggerLongerThanTheLimit()
    {
        var trigger = new string('a', IpcActionRules.MaxTriggerLength + 1);

        Assert.False(IpcActionRules.IsWellFormedTrigger(trigger));
        Assert.True(
            IpcActionRules.IsWellFormedTrigger(new string('a', IpcActionRules.MaxTriggerLength)));
    }

    [Fact]
    public void ActionResult_RoundTripsWithItemsAndCamelCaseStatuses()
    {
        var payload = new IpcActionResultPayload
        {
            Status = ActionStatus.Partial,
            Mechanism = "device-disable",
            VerifiedState = "1 disabled, 1 failed",
            Message = "Camera 2 could not be disabled.",
            Detail = "setupapi: 5",
            Items =
            [
                new IpcActionItemPayload
                {
                    ItemId = "USB\\VID_1234&PID_5678\\7&1&0",
                    Status = ActionStatus.Ok,
                    VerifiedState = "disabled",
                },
                new IpcActionItemPayload
                {
                    ItemId = "USB\\VID_1234&PID_5678\\7&2&0",
                    Status = ActionStatus.Failed,
                    VerifiedState = "enabled",
                    Message = "The device refused the disable request.",
                },
            ],
        };

        var element = JsonSerializer.SerializeToElement(payload, IpcJson.Options);
        Assert.Equal("partial", element.GetProperty("status").GetString());
        Assert.Equal("ok", element.GetProperty("items")[0].GetProperty("status").GetString());
        Assert.False(element.GetProperty("items")[1].TryGetProperty("detail", out _));

        Assert.True(IpcPayload.TryRead(element, out IpcActionResultPayload? read, out var problem));
        Assert.Null(problem);
        Assert.Equal(ActionStatus.Partial, read!.Status);
        Assert.Equal("device-disable", read.Mechanism);
        Assert.Equal(2, read.Items.Count);
        Assert.Equal(ActionStatus.Failed, read.Items[1].Status);
        Assert.Equal("enabled", read.Items[1].VerifiedState);
    }

    [Fact]
    public void ActionResult_OmitsAbsentOptionalFields()
    {
        var payload = new IpcActionResultPayload
        {
            Status = ActionStatus.Ok,
            Mechanism = "device-disable",
            VerifiedState = "disabled",
        };

        var element = JsonSerializer.SerializeToElement(payload, IpcJson.Options);

        Assert.False(element.TryGetProperty("message", out _));
        Assert.False(element.TryGetProperty("detail", out _));
        Assert.Empty(element.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public void ActionResult_RejectsAnUnknownStatusName()
    {
        var element = Element(
            "{\"status\":\"finished\",\"mechanism\":\"device-disable\"}");

        Assert.False(IpcPayload.TryRead(element, out IpcActionResultPayload? read, out var problem));
        Assert.Null(read);
        Assert.NotNull(problem);
    }
}
