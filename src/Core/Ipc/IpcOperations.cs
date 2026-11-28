namespace DeviceControl.Core.Ipc;

/// <summary>
/// The closed allowlist of operation names the service accepts.
/// </summary>
/// <remarks>
/// <para>
/// <b>Clients name an operation, never a target.</b> No operation accepts a device instance
/// id, a file path, an executable, or an argument. The service resolves every target itself
/// from its own state, so a caller cannot point the privileged side at hardware it chose.
/// That property is worth more than the pipe ACL and must not be weakened by adding a
/// target-bearing operation.
/// </para>
/// <para>
/// <b>Operation names bump the protocol version.</b> The allowlist is part of the frozen
/// contract, so adding <see cref="Record"/> at M2-5 moved <see cref="IpcProtocol.Version"/>
/// from 1 to 2 (owner decision 11), and adding <see cref="Action"/> at M3-0 moved it from 2
/// to 3 (owner decision 15). A mismatched pair is refused with
/// <see cref="IpcErrorCode.ProtocolMismatch"/> instead of half-working.
/// </para>
/// <para>
/// Names are matched with ordinal comparison: <c>Status</c> and <c>status </c> are not
/// operations.
/// </para>
/// </remarks>
public static class IpcOperations
{
    /// <summary>Returns service identity and liveness. Implemented at M2-2.</summary>
    public const string Status = "status";

    /// <summary>Proves the app is alive, so the recovery watchdog can tell a crash from a stop.</summary>
    public const string Heartbeat = "heartbeat";

    /// <summary>Restores every recorded mechanism and clears what was restored.</summary>
    public const string Restore = "restore";

    /// <summary>Clears state without restoring. Reserved; not implemented in this build.</summary>
    public const string Reset = "reset";

    /// <summary>
    /// Records that the app changed one mechanism, or that it put one back.
    /// </summary>
    /// <remarks>
    /// The payload names a mechanism key, a prior state and an action id. It never carries a
    /// device instance id, so the service restores only the mechanism the app actually owns.
    /// </remarks>
    public const string Record = "record";

    /// <summary>
    /// Asks the service to execute one built-in device action on hardware only session 0 can
    /// reach.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The payload names a semantic action id (<c>camera.off</c>) and a trigger label for the
    /// log. It never names a device instance id, a class GUID, a path, or an argument: the
    /// service resolves its own targets, exactly as it does for <see cref="Restore"/>.
    /// </para>
    /// <para>
    /// This is deliberately not the M0-10 spike's <c>device.cycle</c>: that operation carried an
    /// instance id, which is the one thing this allowlist must never accept.
    /// </para>
    /// </remarks>
    public const string Action = "action";

    private static readonly IReadOnlyList<string> Allowlist = Array.AsReadOnly<string>(
    [
        Status,
        Heartbeat,
        Restore,
        Reset,
        Record,
        Action,
    ]);

    /// <summary>Every operation name the service will route, implemented or not.</summary>
    /// <remarks>
    /// Read-only by construction: the backing array is private, so no caller can add an
    /// operation to the security boundary by casting the result back to an array.
    /// </remarks>
    public static IReadOnlyList<string> Allowed => Allowlist;

    /// <summary>True when <paramref name="operation"/> is in the allowlist.</summary>
    /// <param name="operation">Candidate name; null and whitespace are never allowed.</param>
    public static bool IsAllowed(string? operation)
    {
        if (string.IsNullOrWhiteSpace(operation))
        {
            return false;
        }

        foreach (var allowed in Allowlist)
        {
            if (string.Equals(allowed, operation, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the operation is allowlisted and implemented in this build.</summary>
    /// <param name="operation">Candidate name.</param>
    /// <remarks>
    /// A reserved-but-unimplemented operation is answered with
    /// <see cref="IpcErrorCode.Unavailable"/>, never with a silent success.
    /// </remarks>
    public static bool IsImplemented(string? operation) =>
        string.Equals(operation, Status, StringComparison.Ordinal)
        || string.Equals(operation, Heartbeat, StringComparison.Ordinal)
        || string.Equals(operation, Restore, StringComparison.Ordinal)
        || string.Equals(operation, Record, StringComparison.Ordinal)
        || string.Equals(operation, Action, StringComparison.Ordinal);
}
