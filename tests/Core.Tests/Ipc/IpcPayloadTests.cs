using System.Text.Json;
using DeviceControl.Core.Ipc;
using Xunit;

namespace DeviceControl.Core.Tests.Ipc;

public sealed class IpcPayloadTests
{
    private static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Record_RoundTripsThroughTheStrictReader()
    {
        var payload = new IpcRecordPayload
        {
            ActionId = "mic.off",
            Mechanism = "mic",
            PriorState = "unmuted",
            RestoreRequired = true,
        };

        var element = JsonSerializer.SerializeToElement(payload, IpcJson.Options);

        Assert.True(IpcPayload.TryRead(element, out IpcRecordPayload? read, out var problem));
        Assert.Null(problem);
        Assert.Equal(payload, read);
    }

    [Fact]
    public void Record_RejectsAMissingRequiredMember()
    {
        var element = Element(
            "{\"actionId\":\"mic.off\",\"mechanism\":\"mic\",\"priorState\":\"unmuted\"}");

        Assert.False(IpcPayload.TryRead(element, out IpcRecordPayload? read, out var problem));
        Assert.Null(read);
        Assert.Contains("restoreRequired", problem!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Record_RejectsAnUnknownMember()
    {
        var element = Element(
            "{\"actionId\":\"mic.off\",\"mechanism\":\"mic\",\"priorState\":\"unmuted\","
            + "\"restoreRequired\":true,\"deviceInstanceId\":\"USB\\\\x\"}");

        Assert.False(IpcPayload.TryRead(element, out IpcRecordPayload? read, out var problem));
        Assert.Null(read);
        Assert.NotNull(problem);
    }

    [Fact]
    public void Record_RejectsADuplicateMember()
    {
        var element = Element(
            "{\"actionId\":\"mic.off\",\"mechanism\":\"mic\",\"priorState\":\"unmuted\","
            + "\"restoreRequired\":true,\"restoreRequired\":false}");

        Assert.False(IpcPayload.TryRead(element, out IpcRecordPayload? read, out var problem));
        Assert.Null(read);
        Assert.NotNull(problem);
    }

    [Fact]
    public void Record_RejectsANullPayload()
    {
        Assert.False(IpcPayload.TryRead(null, out IpcRecordPayload? read, out var problem));
        Assert.Null(read);
        Assert.Contains("requires a payload", problem!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Record_RejectsAnEmptyObject()
    {
        Assert.False(IpcPayload.TryRead(Element("{}"), out IpcRecordPayload? read, out var problem));
        Assert.Null(read);
        Assert.NotNull(problem);
    }

    [Fact]
    public void Record_RejectsANonBooleanRestoreFlag()
    {
        var element = Element(
            "{\"actionId\":\"mic.off\",\"mechanism\":\"mic\",\"priorState\":\"unmuted\","
            + "\"restoreRequired\":\"true\"}");

        Assert.False(IpcPayload.TryRead(element, out IpcRecordPayload? read, out var problem));
        Assert.Null(read);
        Assert.NotNull(problem);
    }

    [Fact]
    public void Heartbeat_RoundTripsAndRejectsANonGuid()
    {
        var id = Guid.NewGuid();
        var good = JsonSerializer.SerializeToElement(
            new IpcHeartbeatPayload { AppInstanceId = id },
            IpcJson.Options);

        Assert.True(IpcPayload.TryRead(good, out IpcHeartbeatPayload? read, out _));
        Assert.Equal(id, read!.AppInstanceId);

        var bad = Element("{\"appInstanceId\":\"not-a-guid\"}");
        Assert.False(IpcPayload.TryRead(bad, out IpcHeartbeatPayload? _, out var problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void RestoreResult_OmitsANullRefusalReason()
    {
        var payload = new IpcRestoreResultPayload
        {
            Restored = 1,
            Skipped = 0,
            Failed = 0,
            Remaining = 0,
            StateWritten = true,
        };

        var element = JsonSerializer.SerializeToElement(payload, IpcJson.Options);
        Assert.False(element.TryGetProperty("refusalReason", out _));

        Assert.True(IpcPayload.TryRead(element, out IpcRestoreResultPayload? read, out _));
        Assert.Equal(payload, read);
    }

    [Fact]
    public void RecoveryState_RequiresBothMembers()
    {
        var good = Element("{\"restorePending\":true,\"pendingCount\":1,\"stateUsable\":true}");
        Assert.True(IpcPayload.TryRead(good, out IpcRecoveryStatePayload? read, out _));
        Assert.True(read!.RestorePending);
        Assert.Equal(1, read.PendingCount);
        Assert.True(read.StateUsable);

        var missing = Element("{\"restorePending\":true,\"stateUsable\":true}");
        Assert.False(IpcPayload.TryRead(missing, out IpcRecoveryStatePayload? _, out var problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void RestorePayload_RoundTripsMode_AndRejectsEmptyObject()
    {
        var element = JsonSerializer.SerializeToElement(
            new IpcRestorePayload { Mode = IpcRestoreMode.CleanExit },
            IpcJson.Options);

        Assert.True(IpcPayload.TryRead(element, out IpcRestorePayload? parsed, out _));
        Assert.Equal(IpcRestoreMode.CleanExit, parsed!.Mode);

        Assert.False(IpcPayload.TryRead(Element("{}"), out IpcRestorePayload? _, out _));
    }

    [Fact]
    public void ActionPayload_V4FieldsRoundTrip_AndTargetValidationEnforcesHygiene()
    {
        var payload = new IpcActionPayload
        {
            ActionId = "camera.off",
            Trigger = "hotkey",
            TargetDevice = @"USB\VID_046D&PID_085E\7&2b0f8a1c&0&0000",
            PersistOnCleanExit = true,
            PersistOnReboot = false,
        };

        var element = JsonSerializer.SerializeToElement(payload, IpcJson.Options);
        Assert.True(IpcPayload.TryRead(element, out IpcActionPayload? read, out _));
        Assert.Equal(payload, read);

        Assert.True(IpcActionRules.IsValidTargetDevice(null));
        Assert.True(IpcActionRules.IsValidTargetDevice(@"USB\VID_046D&PID_085E\0000"));
        Assert.False(IpcActionRules.IsValidTargetDevice(""));
        Assert.False(IpcActionRules.IsValidTargetDevice("  camera  "));
        Assert.False(IpcActionRules.IsValidTargetDevice("cam\0id"));
    }
}
