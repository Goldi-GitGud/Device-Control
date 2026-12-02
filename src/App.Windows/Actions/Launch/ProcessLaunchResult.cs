namespace DeviceControl.App.Windows.Actions.Launch;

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
