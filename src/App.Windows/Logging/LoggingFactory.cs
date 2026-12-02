using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Logging;

public static class LoggingFactory
{
    public const string FileNamePrefix = "app";

    public const string FileNamePattern = FileNamePrefix + "-*.log*";

    public static AppLog Create(ConfigDocument document, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Create(document.Settings.Logging, directory);
    }

    public static AppLog Create(ConfigLogging settings, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var logDirectory = string.IsNullOrWhiteSpace(directory) ? AppPaths.LogDirectory : directory;
        var fileName = PerProcessFileName();
        var filePath = Path.Combine(logDirectory, fileName);

        // Housekeeping before the new file exists: old runs cannot accumulate forever, and the
        // current file is never a candidate. Failures are ignored inside Clean.
        LogRetention.Clean(logDirectory, FileNamePattern, keepPath: filePath);

        var sink = new FileLogSink(logDirectory, fileName);
        var logger = new StructuredLogger(sink, LogLevels.FromConfig(settings.Level));
        return new AppLog(logger, sink);
    }

    public static string PerProcessFileName()
        => FileNamePrefix + "-" + Environment.ProcessId + ".log";
}

public sealed class AppLog : IDisposable
{
    private readonly StructuredLogger _logger;
    private readonly FileLogSink _sink;
    private int _flushed;

    internal AppLog(StructuredLogger logger, FileLogSink sink)
    {
        _logger = logger;
        _sink = sink;
    }

    public ILogger Logger => _logger;

    public string FilePath => _sink.FilePath;

    public void ApplySettings(ConfigLogging settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _logger.MinimumLevel = LogLevels.FromConfig(settings.Level);
    }

    public void WriteStartup()
    {
        WriteLifecycle(
            "Application started (log level: " + LogLevels.ToWireName(_logger.MinimumLevel) + ").",
            "startup");
    }

    public void WriteReload(int triggerCount, bool hotkeysRunning)
    {
        WriteLifecycle(
            "Configuration reloaded (log level: " + LogLevels.ToWireName(_logger.MinimumLevel)
                + ", configured triggers: " + triggerCount
                + ", hotkeys running: " + (hotkeysRunning ? "yes" : "no") + ").",
            "reload");
    }

    public void Shutdown()
    {
        WriteLifecycle("Application stopped; flushing the log.", "shutdown");
        Dispose();
    }

    private void WriteLifecycle(string message, string eventName)
    {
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
            // Lifecycle logging must never break startup, reload, or shutdown.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _flushed, 1) != 0)
        {
            return;
        }

        try
        {
            _logger.Dispose();
        }
        catch (Exception)
        {
            // A failed flush must not block shutdown.
        }
    }
}
