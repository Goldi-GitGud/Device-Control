namespace DeviceControl.Service.Windows.Actions;

/// <summary>
/// The one action executor in this service process.
/// </summary>
/// <remarks>
/// <para>
/// The executor is built by the worker that owns the state file and the restore engine, and it
/// is published here because the IPC worker starts independently: a request can arrive before
/// the executor exists. Reading it per request keeps the two workers in any start order without
/// a promise the host does not make.
/// </para>
/// <para>
/// An <c>action</c> that arrives before the executor exists is answered <c>Unavailable</c>. It
/// is never treated as a success, because the caller would then believe hardware had changed.
/// </para>
/// </remarks>
public static class ActionServices
{
    private static IActionCommandExecutor? _current;

    /// <summary>The executor, or null while the owning worker is starting or stopped.</summary>
    public static IActionCommandExecutor? Current => Volatile.Read(ref _current);

    internal static void Bind(IActionCommandExecutor executor) =>
        Interlocked.Exchange(ref _current, executor);

    internal static void Release(IActionCommandExecutor executor) =>
        Interlocked.CompareExchange(ref _current, null, executor);
}
