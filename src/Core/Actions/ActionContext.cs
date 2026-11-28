namespace DeviceControl.Core.Actions;

/// <summary>
/// Immutable information passed to a handler for one invocation.
/// </summary>
public sealed record ActionContext
{
    /// <summary>Opaque action identifier from the request.</summary>
    public required string ActionId { get; init; }

    /// <summary>Device or target key from the request.</summary>
    public required string DeviceKey { get; init; }

    /// <summary>Layer of the selected mechanism.</summary>
    public required ActionLayer Layer { get; init; }

    /// <summary>Opaque trigger label from the request.</summary>
    public required string Trigger { get; init; }
}
