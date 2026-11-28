namespace DeviceControl.Core.Actions;

/// <summary>
/// Published once for every request that returns an <see cref="ActionResult"/>.
/// </summary>
/// <remarks>
/// This includes repeat-guard suppressions. A suppressed request never invoked the handler and
/// changed no state; its <see cref="ActionResult.Failure"/> is
/// <see cref="ActionFailureKind.SuppressedByRepeatGuard"/> and its duration covers only the time
/// taken to reject the repeat. Tray notifications should ignore that failure kind because there was
/// no state change, while logging can still record that a repeat was rejected.
/// </remarks>
public sealed record ActionCompleted
{
    /// <summary>UTC timestamp when the outcome was published.</summary>
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>Opaque action identifier from the request.</summary>
    public required string ActionId { get; init; }

    /// <summary>Device or target key from the request.</summary>
    public required string DeviceKey { get; init; }

    /// <summary>Opaque trigger label from the request.</summary>
    public required string Trigger { get; init; }

    /// <summary>Layer of the mechanism that produced the outcome.</summary>
    public required ActionLayer Layer { get; init; }

    /// <summary>Measured duration from request acceptance to result publication.</summary>
    public required TimeSpan Duration { get; init; }

    /// <summary>The final outcome.</summary>
    public required ActionResult Result { get; init; }
}

/// <summary>
/// Synchronous completion callback for logging, tray notifications, and similar observers.
/// </summary>
/// <remarks>
/// The dispatcher invokes observers on a dispatch/thread-pool thread before returning the result.
/// An observer must return quickly, must not block, and must not throw; the dispatcher isolates
/// observer exceptions so one observer cannot break dispatch or hide the outcome from another
/// observer. Queue work internally if the observer needs to do I/O, and marshal to the UI thread
/// for tray notifications.
/// </remarks>
public interface IActionObserver
{
    /// <summary>Called exactly once for every dispatched request that reached the queue.</summary>
    void OnCompleted(ActionCompleted completed);
}
