using System.ComponentModel;
using System.Diagnostics;

namespace DeviceControl.App.Windows.Actions.Launch;

public interface IProcessLauncher
{
    ProcessLaunchResult Start(ProcessStartInfo startInfo);
}

public sealed record ProcessLaunchResult
{
    public required bool Accepted { get; init; }

    public int? ProcessId { get; init; }

    public string? FailureMessage { get; init; }

    public string? FailureDetail { get; init; }

    public static ProcessLaunchResult Started(int processId) => new()
    {
        Accepted = true,
        ProcessId = processId,
    };

    public static ProcessLaunchResult ShellAccepted() => new()
    {
        Accepted = true,
    };

    public static ProcessLaunchResult Failed(string message, string? detail = null) => new()
    {
        Accepted = false,
        FailureMessage = message,
        FailureDetail = detail,
    };
}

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
