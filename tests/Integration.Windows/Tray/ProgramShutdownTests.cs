using System.Diagnostics;
using DeviceControl.App.Windows;
using DeviceControl.App.Windows.Startup;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

/// <summary>
/// F3: <c>--shutdown</c> must wait for the running instance to release its guard, and must
/// distinguish "no instance" (2) from "did not exit in time" (1) from a clean shutdown (0).
/// </summary>
public sealed class ProgramShutdownTests
{
    [Fact]
    public async Task ShutdownWaitsUntilTheRunningInstanceReleasesTheGuard()
    {
        var name = NewName();
        var running = new SingleInstanceGuard(name);
        Assert.True(running.TryAcquire());

        using var requester = new SingleInstanceGuard(name);
        var release = Task.Run(async () =>
        {
            await Task.Delay(200);
            running.Dispose();
        });

        var stopwatch = Stopwatch.StartNew();
        var code = Program.RequestShutdown(requester, TimeSpan.FromSeconds(5));
        stopwatch.Stop();
        await release;

        Assert.Equal(0, code);
        Assert.True(
            stopwatch.Elapsed >= TimeSpan.FromMilliseconds(150),
            "--shutdown must wait for the mutex to be released, but it returned after "
                + stopwatch.ElapsedMilliseconds + " ms.");
    }

    [Fact]
    public void ShutdownWithoutARunningInstanceReturnsNoInstance()
    {
        using var requester = new SingleInstanceGuard(NewName());
        var stopwatch = Stopwatch.StartNew();

        var code = Program.RequestShutdown(requester, TimeSpan.FromSeconds(5));
        stopwatch.Stop();

        Assert.Equal(2, code);
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(2),
            "there is nothing to wait for without a running instance.");
    }

    [Fact]
    public void ShutdownThatTimesOutReturnsOne()
    {
        var name = NewName();
        using var running = new SingleInstanceGuard(name);
        Assert.True(running.TryAcquire());

        using var requester = new SingleInstanceGuard(name);
        var stopwatch = Stopwatch.StartNew();

        var code = Program.RequestShutdown(requester, TimeSpan.FromMilliseconds(250));
        stopwatch.Stop();

        Assert.Equal(1, code);
        Assert.True(
            stopwatch.Elapsed >= TimeSpan.FromMilliseconds(200),
            "the bounded wait must actually elapse before reporting a timeout.");
    }

    private static string NewName() => "DeviceControl.Tests." + Guid.NewGuid().ToString("N");
}
