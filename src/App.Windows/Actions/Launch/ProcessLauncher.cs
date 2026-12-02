using System.ComponentModel;
using System.Diagnostics;

namespace DeviceControl.App.Windows.Actions.Launch;

public sealed class ProcessLauncher : IProcessLauncher
{
    public ProcessLaunchResult Start(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        try
        {
            using var process = Process.Start(startInfo);

            // The shell does not always hand back a process (for example when a document is
            // opened by an already-running instance). Null means the request was accepted.
            return process is null
                ? ProcessLaunchResult.ShellAccepted()
                : ProcessLaunchResult.Started(process.Id);
        }
        catch (Win32Exception exception)
        {
            return ProcessLaunchResult.Failed(
                "The launch failed: " + exception.Message,
                $"Win32 error {exception.NativeErrorCode}: {exception.Message}");
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
        {
            return ProcessLaunchResult.Failed(
                "The launch failed: " + exception.Message,
                exception.GetType().Name + ": " + exception.Message);
        }
    }
}
