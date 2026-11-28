namespace DeviceControl.Service.Windows.Recovery;

/// <summary>
/// The one recovery coordinator in this service process.
/// </summary>
/// <remarks>
/// <para>
/// Workers are discovered and started independently, so the IPC worker may start before the
/// recovery worker. Both are trusted code in the same assembly and there is exactly one service
/// process per machine, so the coordinator is published here and read per request instead of
/// forcing a start order the catalog does not promise.
/// </para>
/// <para>
/// A request that arrives before the coordinator exists is answered
/// <c>Unavailable</c>; it never falls through to a success that is not backed by a record.
/// </para>
/// </remarks>
public static class RecoveryServices
{
    private static RecoveryCoordinator? _current;

    /// <summary>The coordinator, or null while the recovery worker is starting or stopped.</summary>
    public static RecoveryCoordinator? Current => Volatile.Read(ref _current);

    internal static void Bind(RecoveryCoordinator coordinator) =>
        Interlocked.Exchange(ref _current, coordinator);

    internal static void Release(RecoveryCoordinator coordinator) =>
        Interlocked.CompareExchange(ref _current, null, coordinator);
}
