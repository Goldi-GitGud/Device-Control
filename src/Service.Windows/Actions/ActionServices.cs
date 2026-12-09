using DeviceControl.Core.Actions;

namespace DeviceControl.Service.Windows.Actions;

public static class ActionServices
{
    private static IActionCommandExecutor? _current;

    public static IActionCommandExecutor? Current => Volatile.Read(ref _current);

    internal static void Bind(IActionCommandExecutor executor) =>
        Interlocked.Exchange(ref _current, executor);

    internal static void Release(IActionCommandExecutor executor) =>
        Interlocked.CompareExchange(ref _current, null, executor);
}
