using System.ComponentModel;
using System.Diagnostics;

namespace DeviceControl.App.Windows.Actions.Launch;

/// <summary>
/// Starts processes with <see cref="Process.Start(ProcessStartInfo)"/>.
/// </summary>
/// <remarks>
/// Every failure path returns a <see cref="ProcessLaunchResult"/>; a launch never throws into
/// the dispatcher. The <see cref="Process"/> object is disposed after its id is read, which does
/// not affect the started process.
/// </remarks>
public sealed class ProcessLauncher : IProcessLauncher
{
    /// <inheritdoc />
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
