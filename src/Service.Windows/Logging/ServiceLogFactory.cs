using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.Logging;

public static class ServiceLogFactory
{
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

    public ILogger Logger => _logger;

    public string FilePath => _sink.FilePath;

    public string? LastSinkError => _sink.LastError;

    public int FailedWriteCount => _sink.FailedWriteCount;

    public LogLevel MinimumLevel
    {
        get => _logger.MinimumLevel;
        set => _logger.MinimumLevel = value;
    }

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

    public void Shutdown()
    {
        WriteLifecycle("Service log shutting down; flushing.", "service.log.shutdown");
        Dispose();
    }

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
