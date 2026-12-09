namespace DeviceControl.Core.Ipc;

public sealed record IpcCallerIdentity
{
    public required uint ProcessId { get; init; }

    public required string Principal { get; init; }

    public string PrincipalLabel { get; init; } = "sid";

    public required bool IsInteractive { get; init; }

    public required uint? SessionId { get; init; }

    public string Describe() =>
        "pid=" + ProcessId
        + " " + PrincipalLabel + "=" + Principal
        + " session=" + (SessionId is { } session ? session.ToString() : "unknown")
        + " interactive=" + (IsInteractive ? "yes" : "no");
}
