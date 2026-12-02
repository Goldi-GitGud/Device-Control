using System.Text.Json;

namespace DeviceControl.Core.Ipc;

public sealed record IpcEnvelope
{
    public required int ProtocolVersion { get; init; }

    public required string CorrelationId { get; init; }

    public required IpcMessageType MessageType { get; init; }

    public string? Operation { get; init; }

    public JsonElement? Payload { get; init; }

    public IpcError? Error { get; init; }
}
