using System.Diagnostics;
using DeviceControl.App.Windows.Ui.FirstRun;
using DeviceControl.Service.Windows.Recovery;
using Xunit;

namespace DeviceControl.Integration.Windows.Recovery;

public sealed class WindowsClientProcessWatcherTests
{
    [Fact]
    public void TryWatch_ZeroProcessId_ReturnsNull()
    {
        var watch = WindowsClientProcessWatcher.Instance.TryWatch(0, static () => { });
        Assert.Null(watch);
    }

    [Fact]
    public async Task TryWatch_WhenWatchedProcessExits_SignalsCallbackPromptly()
    {
        using var process = StartSleeperProcess();
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            using var watch = WindowsClientProcessWatcher.Instance.TryWatch(
                (uint)process.Id,
                () => exited.TrySetResult());

            Assert.NotNull(watch);
            Assert.Equal((uint)process.Id, watch!.ProcessId);
            Assert.False(exited.Task.IsCompleted);

            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));

            await exited.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            KillIfRunning(process);
        }
    }

    [Fact]
    public async Task Dispose_BeforeWatchedProcessExits_SuppressesCallback()
    {
        using var process = StartSleeperProcess();
        var called = 0;

        try
        {
            var watch = WindowsClientProcessWatcher.Instance.TryWatch(
                (uint)process.Id,
                () => Interlocked.Increment(ref called));
            Assert.NotNull(watch);

            watch!.Dispose();
            watch.Dispose();

            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(100);

            Assert.Equal(0, Volatile.Read(ref called));
        }
        finally
        {
            KillIfRunning(process);
        }
    }

    private static Process StartSleeperProcess()
    {
        var psi = new ProcessStartInfo
        {
            FileName = ServiceScriptValidator.PowerShellExecutablePath,
            Arguments = "-NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        return Process.Start(psi) ?? throw new InvalidOperationException("Failed to start child process.");
    }

    private static void KillIfRunning(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch
        {
        }
    }
}
