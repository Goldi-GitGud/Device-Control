namespace DeviceControl.Core.Ipc;

public static class IpcOperations
{
    public const string Status = "status";

    public const string Heartbeat = "heartbeat";

    public const string Restore = "restore";

    public const string Record = "record";

    public const string Action = "action";

    public const string SyncPersistence = "syncPersistence";

    private static readonly IReadOnlyList<string> Allowlist = Array.AsReadOnly<string>(
    [
        Status,
        Heartbeat,
        Restore,
        Record,
        Action,
        SyncPersistence,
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

    public static bool IsImplemented(string? operation) => IsAllowed(operation);
}
