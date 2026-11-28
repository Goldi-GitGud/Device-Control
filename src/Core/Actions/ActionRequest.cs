namespace DeviceControl.Core.Actions;

/// <summary>
/// The target and identity of one action invocation.
/// </summary>
/// <remarks>
/// The action id is an opaque string owned by the configuration. The dispatcher does not
/// interpret it. <see cref="DeviceKey"/> is the serialization key: requests with the same
/// device key run one at a time, requests with different device keys run in parallel.
/// </remarks>
public sealed record ActionRequest
{
    /// <summary>Opaque action identifier (for example <c>mic.off</c> or <c>camera.off</c>).</summary>
    public required string ActionId { get; init; }

    /// <summary>
    /// Device or target key used for serialization. Different actions on the same key are
    /// serialized; the same action id on different keys may run in parallel.
    /// </summary>
    public required string DeviceKey { get; init; }

    /// <summary>Layer of the selected mechanism.</summary>
    public required ActionLayer Layer { get; init; }

    /// <summary>Opaque trigger label for logging and notifications (for example <c>hotkey</c>, <c>tray</c>, <c>panic</c>).</summary>
    public required string Trigger { get; init; }

    /// <summary>The handler for the selected mechanism. There is no fallback handler.</summary>
    public required IActionHandler Handler { get; init; }

    /// <summary>
    /// Optional timeout for this request. When omitted, <see cref="ActionDispatcherOptions.TimeoutFor"/>
    /// selects the layer default. A panic-all caller passes <see cref="ActionDispatcherOptions.PanicTimeout"/>
    /// here for the whole composite operation.
    /// </summary>
    /// <remarks>
    /// <see cref="Timeout.InfiniteTimeSpan"/> means "no timeout" for this request. Other non-positive
    /// values are rejected, as is any value above the cancellation-timer maximum
    /// (approximately 49.7 days); the dispatcher validates the budget before it enqueues anything.
    /// </remarks>
    public TimeSpan? Timeout { get; init; }
}
