using DeviceControl.Core.Ipc;
using Xunit;

namespace DeviceControl.Core.Tests.Ipc;

public sealed class IpcOperationsTests
{
    [Fact]
    public void Allowed_ContainsExactlyTheFrozenOperations()
    {
        Assert.Equal(
            new[] { "status", "heartbeat", "restore", "reset", "record", "action" },
            IpcOperations.Allowed);
    }

    [Theory]
    [InlineData("status", true)]
    [InlineData("heartbeat", true)]
    [InlineData("restore", true)]
    [InlineData("reset", true)]
    [InlineData("record", true)]
    [InlineData("action", true)]
    [InlineData("Status", false)]
    [InlineData("STATUS", false)]
    [InlineData(" status", false)]
    [InlineData("status ", false)]
    [InlineData("Action", false)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData(null, false)]
    [InlineData("delete-everything", false)]
    public void IsAllowed_IsCaseSensitiveAndExact(string? operation, bool expected)
    {
        Assert.Equal(expected, IpcOperations.IsAllowed(operation));
    }

    [Theory]
    [InlineData("status", true)]
    [InlineData("heartbeat", true)]
    [InlineData("restore", true)]
    [InlineData("reset", false)]
    [InlineData("record", true)]
    [InlineData("action", true)]
    [InlineData("unknown", false)]
    public void IsImplemented_MatchesTheBuild(string operation, bool expected)
    {
        Assert.Equal(expected, IpcOperations.IsImplemented(operation));
    }

    [Fact]
    public void Reset_IsStillReservedAndNotImplemented()
    {
        Assert.True(IpcOperations.IsAllowed(IpcOperations.Reset));
        Assert.False(IpcOperations.IsImplemented(IpcOperations.Reset));
    }
}
