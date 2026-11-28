namespace DeviceControl.App.Windows.Actions.Launch;

/// <summary>
/// Outcome of one process launch attempt, as reported by an <see cref="IProcessLauncher"/>.
/// </summary>
/// <remarks>
/// The result carries only what the OS returned: a process id when the launch produced a
/// handle, or nothing at all when the shell accepted the request without returning a
/// process. <see cref="LaunchActionHandler"/> turns that into the user-visible verified state.
/// </remarks>
public sealed record ProcessLaunchResult
{
    /// <summary>True when the OS accepted the launch request.</summary>
    public required bool Accepted { get; init; }

    /// <summary>The started process id, or null when the shell returned no process handle.</summary>
    public int? ProcessId { get; init; }

    /// <summary>Reason the launch failed. Null when <see cref="Accepted"/> is true.</summary>
    public string? FailureMessage { get; init; }

    /// <summary>Optional diagnostic detail for a failed launch.</summary>
    public string? FailureDetail { get; init; }

    /// <summary>A launch that produced a process handle.</summary>
    public static ProcessLaunchResult Started(int processId) => new()
    {
        Accepted = true,
        ProcessId = processId,
    };

    /// <summary>A launch the shell accepted without returning a process handle.</summary>
    public static ProcessLaunchResult ShellAccepted() => new()
    {
        Accepted = true,
    };

    /// <summary>A launch that failed.</summary>
    public static ProcessLaunchResult Failed(string message, string? detail = null) => new()
    {
        Accepted = false,
        FailureMessage = message,
        FailureDetail = detail,
    };
}
