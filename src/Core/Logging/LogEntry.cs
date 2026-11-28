namespace DeviceControl.Core.Logging;

/// <summary>
/// One structured log line. Action lines carry the dispatcher's values verbatim;
/// lifecycle lines (startup, reload, shutdown) fill only the optional fields they need.
/// </summary>
/// <remarks>
/// Field names serialize as camelCase JSON with nulls omitted, for example:
/// <c>{"timestamp":"...","level":"info","event":"action","actionId":"mic.off",
/// "deviceKey":"mic","trigger":"hotkey","layer":"L2Device","durationMs":250,
/// "result":"Ok","mechanism":"device-disable","message":"Microphone disabled"}</c>.
/// </remarks>
public sealed record LogEntry
{
    /// <summary>UTC timestamp of the event. Log files render it in local time with its offset.</summary>
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>Severity used for filtering and for the <c>level</c> field.</summary>
    public required LogLevel Level { get; init; }

    /// <summary>Short event name, for example <c>action</c>, <c>startup</c>, or <c>shutdown</c>.</summary>
    public string? Event { get; init; }

    /// <summary>Opaque action identifier from the request.</summary>
    public string? ActionId { get; init; }

    /// <summary>Device or target key from the request.</summary>
    public string? DeviceKey { get; init; }

    /// <summary>Opaque trigger label from the request.</summary>
    public string? Trigger { get; init; }

    /// <summary>Layer of the mechanism, as the dispatcher named it (<c>L1OperatingSystem</c>, <c>L2Device</c>, <c>UserSession</c>).</summary>
    public string? Layer { get; init; }

    /// <summary>Measured duration in milliseconds.</summary>
    public double? DurationMs { get; init; }

    /// <summary>Outcome as the dispatcher named it (<c>Ok</c>, <c>Partial</c>, <c>Failed</c>).</summary>
    public string? Result { get; init; }

    /// <summary>Stable label of the selected mechanism.</summary>
    public string? Mechanism { get; init; }

    /// <summary>Failure classification when the result failed, otherwise null.</summary>
    public string? Failure { get; init; }

    /// <summary>Human-readable summary. Never contains file contents, environment dumps, or secrets.</summary>
    public string? Message { get; init; }

    /// <summary>
    /// Diagnostic detail behind a partial or failed result: the endpoint or item that failed and
    /// why. Null for a successful action. This is what makes a failure diagnosable after the fact
    /// — the summary says how many failed, this says which one.
    /// </summary>
    public string? Detail { get; init; }
}
