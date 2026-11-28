namespace DeviceControl.App.Windows.Startup;

/// <summary>
/// Per-user single-instance guard built on a named mutex plus two named events.
/// <para>
/// The mutex decides who owns the tray. The activation event lets a second start tell the
/// running instance to say "already running"; the shutdown event lets a caller ask the
/// running instance to exit cleanly. Names are per-user and never use the
/// <c>Global\</c> namespace, so instances in other sessions are not affected.
/// </para>
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private readonly string mutexName;
    private readonly string signalName;
    private readonly string shutdownName;

    private Mutex? mutex;
    private EventWaitHandle? signal;
    private EventWaitHandle? shutdown;
    private int disposed;

    /// <summary>
    /// Creates a guard. <paramref name="name"/> overrides the default per-user name;
    /// tests use a unique value so they can never collide with a real instance.
    /// </summary>
    public SingleInstanceGuard(string? name = null)
    {
        var baseName = string.IsNullOrWhiteSpace(name) ? AppPaths.SingleInstanceName : name;
        mutexName = baseName;
        signalName = baseName + ".Activate";
        shutdownName = baseName + ".Shutdown";
    }

    /// <summary>True when this guard created and holds the mutex.</summary>
    public bool IsAcquired => Volatile.Read(ref mutex) is not null;

    /// <summary>
    /// Handle a running instance can wait on to learn that another start happened.
    /// Null until <see cref="TryAcquire"/> succeeds.
    /// </summary>
    public WaitHandle? SignalHandle => Volatile.Read(ref signal);

    /// <summary>
    /// Handle a running instance can wait on to learn that a clean shutdown was requested.
    /// Null until <see cref="TryAcquire"/> succeeds.
    /// </summary>
    public WaitHandle? ShutdownHandle => Volatile.Read(ref shutdown);

    /// <summary>
    /// Tries to become the running instance. Returns false when another instance already
    /// holds the mutex; no event handles are created in that case.
    /// </summary>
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

    /// <summary>
    /// Tells the running instance that a second start happened. Returns false when no
    /// running instance is listening.
    /// </summary>
    public bool SignalRunningInstance() => SetNamedEvent(signalName);

    /// <summary>
    /// Asks the running instance to exit cleanly. Returns false when no running
    /// instance is listening.
    /// </summary>
    public bool SignalShutdown() => SetNamedEvent(shutdownName);

    /// <summary>
    /// Waits, bounded by <paramref name="timeout"/>, until no instance owns the single-instance
    /// mutex. Used by <c>--shutdown</c> so a following start does not race a dying instance.
    /// </summary>
    /// <remarks>
    /// The running instance owns the mutex but never calls <c>ReleaseMutex</c>; it releases it
    /// by closing the handle during shutdown, which destroys the named object once the last
    /// handle closes. This method therefore probes for the named object rather than trying to
    /// acquire it, so the probe never steals the name from a starting instance.
    /// </remarks>
    /// <returns>True when the mutex is gone; false when it is still owned at the deadline.</returns>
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

    /// <inheritdoc />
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
