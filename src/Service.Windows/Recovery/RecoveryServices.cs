using DeviceControl.Core.Recovery;

namespace DeviceControl.Service.Windows.Recovery;

public static class RecoveryServices
{
    private static RecoveryCoordinator? _current;

    public static RecoveryCoordinator? Current => Volatile.Read(ref _current);

    internal static void Bind(RecoveryCoordinator coordinator) =>
        Interlocked.Exchange(ref _current, coordinator);

    internal static void Release(RecoveryCoordinator coordinator) =>
        Interlocked.CompareExchange(ref _current, null, coordinator);
}
