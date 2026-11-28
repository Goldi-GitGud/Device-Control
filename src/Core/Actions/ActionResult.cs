namespace DeviceControl.Core.Actions;

/// <summary>
/// Final outcome of one dispatched action request.
/// </summary>
/// <remarks>
/// <para>
/// The dispatcher measures <see cref="Duration"/> from request acceptance to result publication,
/// so it includes time spent waiting for the device queue. The completion event carries
/// the timestamp and trigger; see <see cref="ActionCompleted"/>.
/// </para>
/// <para>
/// <b>Contract holes that callers must tolerate:</b> a <see cref="ActionStatus.Failed"/> result may
/// still carry <see cref="VerifiedState"/> when the handler supplied one (for example a failed
/// action that could be read back, or a contract violation built from a handler result).
/// <see cref="Items"/> supplied by the handler are propagated even for a top-level
/// <see cref="ActionStatus.Ok"/> result; they are not rejected there. <see cref="Message"/>,
/// <see cref="Detail"/>, and <see cref="VerifiedState"/> may all be null.
/// </para>
/// </remarks>
public sealed record ActionResult
{
    /// <summary>Opaque action identifier from the request.</summary>
    public required string ActionId { get; init; }

    /// <summary>Device or target key from the request.</summary>
    public required string DeviceKey { get; init; }

    /// <summary>Layer of the mechanism that produced this result.</summary>
    public required ActionLayer Layer { get; init; }

    /// <summary>Overall outcome.</summary>
    public required ActionStatus Status { get; init; }

    /// <summary>Stable label of the selected mechanism.</summary>
    public required string Mechanism { get; init; }

    /// <summary>Measured time from request acceptance to result publication.</summary>
    public required TimeSpan Duration { get; init; }

    /// <summary>The state read back from the target, or null when no readback was possible.</summary>
    public string? VerifiedState { get; init; }

    /// <summary>Human-readable summary suitable for a log line or tray notification.</summary>
    public string? Message { get; init; }

    /// <summary>Optional diagnostic detail.</summary>
    public string? Detail { get; init; }

    /// <summary>Per-item results for multi-target actions, especially partial outcomes.</summary>
    public IReadOnlyList<ActionItemResult> Items { get; init; } = Array.Empty<ActionItemResult>();

    /// <summary>
    /// Failure classification. Null for successful and partial outcomes.
    /// </summary>
    public ActionFailureKind? Failure { get; init; }
}
