namespace DeviceControl.Core.Ipc;

/// <summary>
/// A failure reported to the caller.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Message"/> is for the operator: short, stable, and free of secrets, file paths,
/// or exception text. <see cref="Detail"/> is optional diagnostic context and must not carry
/// more than <see cref="Message"/> does.
/// </para>
/// <para>
/// An error is never combined with a payload on the same response; the codec rejects that.
/// </para>
/// </remarks>
public sealed record IpcError
{
    /// <summary>The closed failure code.</summary>
    public required IpcErrorCode Code { get; init; }

    /// <summary>Short human-readable explanation. Never blank.</summary>
    public required string Message { get; init; }

    /// <summary>Optional diagnostic context, or null.</summary>
    public string? Detail { get; init; }
}
