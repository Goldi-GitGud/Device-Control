using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.Logging;

/// <summary>
/// Builds the service's structured log. The implementation is the shared
/// <see cref="StructuredLogger"/> plus the shared <see cref="FileLogSink"/>; this type only
/// chooses the service location, name, and rotation.
/// </summary>
/// <remarks>
/// <para>
/// The service writes <c>%ProgramData%\DeviceControl\logs\service.log</c>, rotates at 5 MB,
/// and keeps five archives (the <see cref="FileLogSink"/> defaults). It never uses the tray
/// app's <c>%LOCALAPPDATA%</c> sink or <c>TrayDiagnostics</c>: a session-0 process cannot
/// rely on a user profile being loaded.
/// </para>
/// <para>
/// Lifecycle lines (paths, identity, mode, state transitions, stop) are written directly to
/// the sink at <see cref="LogLevel.Information"/> so a configured minimum level cannot drop
/// them. They are evidence of what the service did, not diagnostic noise.
/// </para>
/// </remarks>
public static class ServiceLogFactory
{
    /// <summary>Creates the service log for <paramref name="paths"/>.</summary>
    /// <param name="paths">The per-machine path set. Directory creation is deferred to the first write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="paths"/> is null.</exception>
    public static ServiceLog Create(ServicePaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var sink = new FileLogSink(
            paths.LogDirectory,
            ServicePaths.ServiceLogFileName,
            FileLogSink.DefaultMaxFileBytes,
            FileLogSink.DefaultMaxRotatedFiles);

        var logger = new StructuredLogger(sink, LogLevel.Information);
        return new ServiceLog(logger, sink);
    }
}

/// <summary>
/// The service's structured log: a level-filtering logger plus its rotating file sink.
/// </summary>
public sealed class ServiceLog : IDisposable
{
    private readonly StructuredLogger _logger;
    private readonly FileLogSink _sink;
    private int _disposed;

    internal ServiceLog(StructuredLogger logger, FileLogSink sink)
    {
        _logger = logger;
        _sink = sink;
    }

    /// <summary>The logger workers and host code write through.</summary>
    public ILogger Logger => _logger;

    /// <summary>Full path of the current log file.</summary>
    public string FilePath => _sink.FilePath;

    /// <summary>The last sink I/O failure, or null when the sink is healthy.</summary>
    public string? LastSinkError => _sink.LastError;

    /// <summary>Number of entries the sink could not persist.</summary>
    public int FailedWriteCount => _sink.FailedWriteCount;

    /// <summary>The current minimum level for non-lifecycle entries.</summary>
    public LogLevel MinimumLevel
    {
        get => _logger.MinimumLevel;
        set => _logger.MinimumLevel = value;
    }

    /// <summary>
    /// Writes a lifecycle line regardless of the configured minimum level.
    /// </summary>
    /// <remarks>
    /// Startup, mode, paths, identity, state transitions, and shutdown must remain visible
    /// even when the level is raised to warning or error. The entry goes straight to the
    /// sink; a failed write is ignored so logging can never break the service.
    /// </remarks>
    /// <param name="message">Human-readable summary. No secrets or environment dumps.</param>
    /// <param name="eventName">Short event name, for example <c>service.state.running</c>.</param>
    public void WriteLifecycle(string message, string eventName)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        try
        {
            _sink.Write(new LogEntry
            {
                Timestamp = DateTimeOffset.UtcNow,
                Level = LogLevel.Information,
                Event = eventName,
                Message = message,
            });
        }
        catch (Exception)
        {
            // Lifecycle logging must never break startup or shutdown.
        }
    }

    /// <summary>
    /// Writes the effective paths and the running identity as two lifecycle lines.
    /// </summary>
    /// <param name="paths">The path set the host is using.</param>
    /// <param name="identity">The identity captured at startup.</param>
    public void WriteStartupContext(ServicePaths paths, ServiceIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(identity);

        WriteLifecycle(
            "Effective paths: root=" + paths.RootDirectory
                + " logs=" + paths.LogDirectory
                + " state=" + paths.StateDirectory
                + " serviceLog=" + paths.ServiceLogPath
                + " stateFile=" + paths.StateFilePath,
            "service.paths");

        WriteLifecycle("Running identity: " + identity.ToLogMessage(), "service.identity");
    }

    /// <summary>Writes the shutdown line, then flushes and closes the file.</summary>
    public void Shutdown()
    {
        WriteLifecycle("Service log shutting down; flushing.", "service.log.shutdown");
        Dispose();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _logger.Dispose();
        }
        catch (Exception)
        {
            // A failed flush must not block service shutdown.
        }
    }
}
