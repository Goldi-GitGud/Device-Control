using System.Text.Json;

namespace DeviceControl.Core.Ipc;

public static class IpcMessages
{
    public static IpcEnvelope Request(string correlationId, string operation, JsonElement? payload = null) =>
        new()
        {
            ProtocolVersion = IpcProtocol.Version,
            CorrelationId = correlationId,
            MessageType = IpcMessageType.Request,
            Operation = operation,
            Payload = payload,
        };

    public static IpcEnvelope Success(IpcEnvelope request, JsonElement? payload = null) =>
        new()
        {
            ProtocolVersion = IpcProtocol.Version,
            CorrelationId = request.CorrelationId,
            MessageType = IpcMessageType.Response,
            Operation = request.Operation,
            Payload = payload,
        };

    public static IpcEnvelope Failure(
        IpcEnvelope request,
        IpcErrorCode code,
        string message,
        string? detail = null) =>
        Failure(request.CorrelationId, request.Operation, code, message, detail);

    public static IpcEnvelope Failure(
        string correlationId,
        string? operation,
        IpcErrorCode code,
        string message,
        string? detail = null) =>
        new()
        {
            ProtocolVersion = IpcProtocol.Version,
            CorrelationId = correlationId,
            MessageType = IpcMessageType.Response,
            Operation = operation,
            Error = new IpcError { Code = code, Message = message, Detail = detail },
        };
}
