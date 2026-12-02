namespace DeviceControl.Service.Windows.Ipc;

public sealed record PipeCallerIdentity
{
    public required uint ProcessId { get; init; }

    public required string Sid { get; init; }

    public required bool IsInteractive { get; init; }

    public required uint? SessionId { get; init; }

    public string Describe() =>
        "pid=" + ProcessId
        + " sid=" + Sid
        + " session=" + (SessionId is { } session ? session.ToString() : "unknown")
        + " interactive=" + (IsInteractive ? "yes" : "no");
}
