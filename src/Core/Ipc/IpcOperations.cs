namespace DeviceControl.Core.Ipc;

public static class IpcOperations
{
    public const string Status = "status";

    public const string Heartbeat = "heartbeat";

    public const string Restore = "restore";

    public const string Reset = "reset";

    public const string Record = "record";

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

    public static IReadOnlyList<string> Allowed => Allowlist;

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

    public static bool IsImplemented(string? operation) =>
        string.Equals(operation, Status, StringComparison.Ordinal)
        || string.Equals(operation, Heartbeat, StringComparison.Ordinal)
        || string.Equals(operation, Restore, StringComparison.Ordinal)
        || string.Equals(operation, Record, StringComparison.Ordinal)
        || string.Equals(operation, Action, StringComparison.Ordinal);
}
