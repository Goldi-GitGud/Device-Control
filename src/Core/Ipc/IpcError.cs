namespace DeviceControl.Core.Ipc;

public sealed record IpcError
{
    public required IpcErrorCode Code { get; init; }

    public required string Message { get; init; }

    public string? Detail { get; init; }
}
