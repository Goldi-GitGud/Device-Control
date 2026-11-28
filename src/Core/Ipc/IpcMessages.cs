using System.Text.Json;

namespace DeviceControl.Core.Ipc;

/// <summary>
/// Builders for the two envelope kinds the protocol allows.
/// </summary>
/// <remarks>
/// Using these instead of object initializers keeps the invariants in one place: every
/// envelope carries the current protocol version, a response mirrors its request's
/// correlation id, and a response never carries a payload and an error together.
/// </remarks>
public static class IpcMessages
{
    /// <summary>Creates a request.</summary>
    /// <param name="correlationId">Caller-chosen GUID in <c>D</c> format.</param>
    /// <param name="operation">An allowlisted operation name, for example <c>status</c>.</param>
    /// <param name="payload">Operation-specific body, or null when the operation takes none.</param>
    public static IpcEnvelope Request(string correlationId, string operation, JsonElement? payload = null) =>
        new()
        {
            ProtocolVersion = IpcProtocol.Version,
            CorrelationId = correlationId,
            MessageType = IpcMessageType.Request,
            Operation = operation,
            Payload = payload,
        };

    /// <summary>Creates the successful response to <paramref name="request"/>.</summary>
    /// <param name="request">The request being answered.</param>
    /// <param name="payload">Operation-specific body, or null when there is none.</param>
    public static IpcEnvelope Success(IpcEnvelope request, JsonElement? payload = null) =>
        new()
        {
            ProtocolVersion = IpcProtocol.Version,
            CorrelationId = request.CorrelationId,
            MessageType = IpcMessageType.Response,
            Operation = request.Operation,
            Payload = payload,
        };

    /// <summary>Creates the failure response to <paramref name="request"/>.</summary>
    /// <param name="request">The request being answered.</param>
    /// <param name="code">A defined <see cref="IpcErrorCode"/>.</param>
    /// <param name="message">Short operator-facing explanation; never a path or exception text.</param>
    /// <param name="detail">Optional diagnostic context.</param>
    public static IpcEnvelope Failure(
        IpcEnvelope request,
        IpcErrorCode code,
        string message,
        string? detail = null) =>
        Failure(request.CorrelationId, request.Operation, code, message, detail);

    /// <summary>Creates a failure response when only the correlation id is known.</summary>
    /// <param name="correlationId">Recovered caller id, or null when the caller cannot be matched.</param>
    /// <param name="operation">The operation being refused, or null when it was never read.</param>
    /// <param name="code">A defined <see cref="IpcErrorCode"/>.</param>
    /// <param name="message">Short operator-facing explanation; never a path or exception text.</param>
    /// <param name="detail">Optional diagnostic context.</param>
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
