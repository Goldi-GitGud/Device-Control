namespace DeviceControl.Core.Ipc;

public sealed record IpcStatusPayload
{
    public required int ServiceProcessId { get; init; }

    public required DateTimeOffset StartedAtUtc { get; init; }
}
