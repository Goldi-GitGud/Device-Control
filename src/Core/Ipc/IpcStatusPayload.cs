namespace DeviceControl.Core.Ipc;

/// <summary>
/// Body of the <see cref="IpcOperations.Status"/> response.
/// </summary>
/// <remarks>
/// Deliberately narrow: it proves the round trip and identifies the answerer without exposing
/// any device, configuration, or state detail. Device state belongs to M2-3 and must not be
/// added here without a decision, because this shape is part of the frozen contract.
/// </remarks>
public sealed record IpcStatusPayload
{
    /// <summary>Process id of the service that answered.</summary>
    public required int ServiceProcessId { get; init; }

    /// <summary>UTC time the service host started.</summary>
    /// <remarks>Producers must supply a UTC value, not a local time with an offset.</remarks>
    public required DateTimeOffset StartedAtUtc { get; init; }
}
