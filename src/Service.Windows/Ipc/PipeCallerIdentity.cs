namespace DeviceControl.Service.Windows.Ipc;

/// <summary>
/// Who was on the other end of one pipe connection, resolved from the client process.
/// </summary>
/// <remarks>
/// This is evidence for the log and the second half of the D8 check. The pipe DACL is the
/// first half: it decides who can connect at all. This record answers who actually did, and
/// whether that token still holds the <c>INTERACTIVE</c> logon SID.
/// </remarks>
public sealed record PipeCallerIdentity
{
    /// <summary>Process id the kernel reported for the connected pipe client.</summary>
    public required uint ProcessId { get; init; }

    /// <summary>The caller's user SID in <c>S-1-5-...</c> form.</summary>
    public required string Sid { get; init; }

    /// <summary>True when the caller's token holds <c>INTERACTIVE</c> (<c>S-1-5-4</c>).</summary>
    public required bool IsInteractive { get; init; }

    /// <summary>Terminal Services session of the caller, or null when it could not be read.</summary>
    public required uint? SessionId { get; init; }

    /// <summary>Single-line description for the service log.</summary>
    public string Describe() =>
        "pid=" + ProcessId
        + " sid=" + Sid
        + " session=" + (SessionId is { } session ? session.ToString() : "unknown")
        + " interactive=" + (IsInteractive ? "yes" : "no");
}
