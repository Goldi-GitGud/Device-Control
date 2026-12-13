namespace DeviceControl.App.Windows.Startup;

public sealed class SingleInstanceGuard : IDisposable
{
    private readonly string mutexName;
    private readonly string signalName;
    private readonly string shutdownName;

    private Mutex? mutex;
    private EventWaitHandle? signal;
    private EventWaitHandle? shutdown;
    private int disposed;

    public SingleInstanceGuard(string? name = null)
    {
        var baseName = string.IsNullOrWhiteSpace(name) ? AppPaths.SingleInstanceName : name;
        mutexName = baseName;
        signalName = baseName + ".Activate";
        shutdownName = baseName + ".Shutdown";
    }

    public string CommandPipeName => mutexName + ".Cmd";

    public bool IsAcquired => Volatile.Read(ref mutex) is not null;

    public WaitHandle? SignalHandle => Volatile.Read(ref signal);

    public WaitHandle? ShutdownHandle => Volatile.Read(ref shutdown);

    public bool TryAcquire()
    {
        ThrowIfDisposed();

        if (IsAcquired)
        {
            return true;
        }

        Mutex created;
        bool createdNew;
        try
        {
            // initial ownership is only granted when the mutex is actually created;
            // when it already exists the caller does not own it.
            created = new Mutex(initiallyOwned: true, mutexName, out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        if (!createdNew)
        {
            created.Dispose();
            return false;
        }

        Volatile.Write(ref mutex, created);
        CreateEventHandles();
        return true;
    }

    public bool SignalRunningInstance() => SetNamedEvent(signalName);

    public bool SignalShutdown() => SetNamedEvent(shutdownName);

    public bool WaitUntilReleased(TimeSpan timeout)
    {
        ThrowIfDisposed();

        if (timeout < TimeSpan.Zero)
        {
            timeout = TimeSpan.Zero;
        }

        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (!MutexExists())
            {
                return true;
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            Thread.Sleep(25);
        }
    }

    private bool MutexExists()
    {
        try
        {
            using var existing = Mutex.OpenExisting(mutexName);
            return true;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            // The object exists but this process may not open it; treat it as still running
            // so the caller reports a timeout instead of a false clean shutdown.
            return true;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        var shutdownHandle = Interlocked.Exchange(ref shutdown, null);
        shutdownHandle?.Dispose();

        var signalHandle = Interlocked.Exchange(ref signal, null);
        signalHandle?.Dispose();

        // Closing the handle while it is owned abandons the mutex, which destroys the
        // named object once the last handle closes. No thread-affine ReleaseMutex call
        // is needed, so disposing from any thread is safe.
        var mutexHandle = Interlocked.Exchange(ref mutex, null);
        mutexHandle?.Dispose();
    }

    private void CreateEventHandles()
    {
        try
        {
            Volatile.Write(ref signal, new EventWaitHandle(false, EventResetMode.AutoReset, signalName));
            Volatile.Write(ref shutdown, new EventWaitHandle(false, EventResetMode.AutoReset, shutdownName));
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            // The mutex still enforces single instance; without the events the second
            // instance simply cannot notify the first one.
        }
    }

    private static bool SetNamedEvent(string name)
    {
        try
        {
            using var handle = EventWaitHandle.OpenExisting(name);
            handle.Set();
            return true;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(SingleInstanceGuard));
        }
    }
}
