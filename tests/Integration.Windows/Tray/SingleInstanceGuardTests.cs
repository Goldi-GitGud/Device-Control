using DeviceControl.App.Windows.Startup;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class SingleInstanceGuardTests
{
    [Fact]
    public void SecondAcquireFailsWhileTheFirstGuardIsHeld()
    {
        var name = NewName();

        using var first = new SingleInstanceGuard(name);
        Assert.True(first.TryAcquire());

        using var second = new SingleInstanceGuard(name);
        Assert.False(second.TryAcquire());
        Assert.False(second.IsAcquired);
    }

    [Fact]
    public void ReleaseAllowsReacquire()
    {
        var name = NewName();

        var first = new SingleInstanceGuard(name);
        Assert.True(first.TryAcquire());

        using (var second = new SingleInstanceGuard(name))
        {
            Assert.False(second.TryAcquire());
        }

        first.Dispose();

        using var third = new SingleInstanceGuard(name);
        Assert.True(third.TryAcquire());
    }

    [Fact]
    public void SecondInstanceSignalsTheRunningInstance()
    {
        var name = NewName();

        using var first = new SingleInstanceGuard(name);
        Assert.True(first.TryAcquire());
        Assert.NotNull(first.SignalHandle);

        using var second = new SingleInstanceGuard(name);
        Assert.False(second.TryAcquire());

        Assert.True(second.SignalRunningInstance());
        Assert.True(first.SignalHandle!.WaitOne(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void SignalShutdownReachesTheRunningInstance()
    {
        var name = NewName();

        using var first = new SingleInstanceGuard(name);
        Assert.True(first.TryAcquire());
        Assert.NotNull(first.ShutdownHandle);

        using var second = new SingleInstanceGuard(name);
        Assert.True(second.SignalShutdown());
        Assert.True(first.ShutdownHandle!.WaitOne(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void SignalWithoutARunningInstanceReturnsFalse()
    {
        using var guard = new SingleInstanceGuard(NewName());

        Assert.False(guard.SignalRunningInstance());
        Assert.False(guard.SignalShutdown());
    }

    [Fact]
    public void DisposeIsIdempotent()
    {
        var guard = new SingleInstanceGuard(NewName());
        Assert.True(guard.TryAcquire());

        guard.Dispose();
        guard.Dispose();

        Assert.False(guard.IsAcquired);
        Assert.Null(guard.SignalHandle);
        Assert.Null(guard.ShutdownHandle);
    }

    private static string NewName() => "DeviceControl.Tests." + Guid.NewGuid().ToString("N");
}
