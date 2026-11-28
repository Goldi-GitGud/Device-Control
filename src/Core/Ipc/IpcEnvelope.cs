using System.Text.Json;

namespace DeviceControl.Core.Ipc;

/// <summary>
/// One message on the wire: a request or the response to one request.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CorrelationId"/> is a <see cref="Guid"/> rendered in <c>D</c> format. The
/// caller generates it; the responder echoes it unchanged, so overlapping calls on one
/// connection can never be matched to the wrong result.
/// </para>
/// <para>
/// <see cref="Payload"/> is deliberately untyped here. The envelope is the frozen part of the
/// contract; each operation defines its own payload shape, which is parsed strictly when the
/// operation handler reads it, and can gain fields without a protocol version bump.
/// </para>
/// <para>
/// A payload element must own its data: build it with <c>JsonSerializer.SerializeToElement</c>
/// or with <c>RootElement.Clone()</c>. An element that still points at a disposed
/// <see cref="JsonDocument"/> cannot be written to the wire.
/// </para>
/// <para>
/// A request carries an operation and no error. A response normally echoes the operation and
/// carries either a payload or an error, never both. It may omit the operation when the request
/// failed before an operation could be read, because there is nothing honest to echo.
/// </para>
/// </remarks>
public sealed record IpcEnvelope
{
    /// <summary>Protocol version. Must equal <see cref="IpcProtocol.Version"/>.</summary>
    public required int ProtocolVersion { get; init; }

    /// <summary>Caller-generated identifier, echoed by the responder.</summary>
    public required string CorrelationId { get; init; }

    /// <summary>Request or response.</summary>
    public required IpcMessageType MessageType { get; init; }

    /// <summary>Allowlisted operation name, for example <c>status</c>.</summary>
    public string? Operation { get; init; }

    /// <summary>Operation-specific body, or null when the operation has none.</summary>
    public JsonElement? Payload { get; init; }

    /// <summary>Failure detail on a response, or null on success and on every request.</summary>
    public IpcError? Error { get; init; }
}
