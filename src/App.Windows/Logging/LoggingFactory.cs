using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Logging;

/// <summary>
/// Builds the structured log for the tray app and owns its lifetime.
/// </summary>
/// <remarks>
/// Files live under <see cref="AppPaths.LogDirectory"/> and are named per process
/// (<c>app-&lt;pid&gt;.log</c>), so a restart never appends to another process's file.
/// The sink rotates at 5 MB and keeps five archives. Nothing is sent anywhere: this is
/// the local, rotating log required by the plan.
/// </remarks>
public static class LoggingFactory
{
    /// <summary>Prefix of the per-process log file name.</summary>
    public const string FileNamePrefix = "app";

    /// <summary>
    /// Pattern matching this app's per-process files and their rotated archives
    /// (<c>app-1234.log</c>, <c>app-1234.log.1</c>).
    /// </summary>
    public const string FileNamePattern = FileNamePrefix + "-*.log*";

    /// <summary>Builds the log for a loaded configuration document.</summary>
    public static AppLog Create(ConfigDocument document, string? directory = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Create(document.Settings.Logging, directory);
    }

    /// <summary>
    /// Builds the log for a logging block. <paramref name="directory"/> defaults to the
    /// application log directory; tests pass their own.
    /// </summary>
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

    /// <summary>The per-process log file name, for example <c>app-12345.log</c>.</summary>
    public static string PerProcessFileName()
        => FileNamePrefix + "-" + Environment.ProcessId + ".log";
}

/// <summary>
/// The tray app's structured log: a level-filtering logger plus its rotating file sink.
/// </summary>
public sealed class AppLog : IDisposable
{
    private readonly StructuredLogger _logger;
    private readonly FileLogSink _sink;
    private int _flushed;

    /// <summary>Wraps a logger that writes through <paramref name="sink"/>.</summary>
    internal AppLog(StructuredLogger logger, FileLogSink sink)
    {
        _logger = logger;
        _sink = sink;
    }

    /// <summary>The logger action observers and lifecycle code write through.</summary>
    public ILogger Logger => _logger;

    /// <summary>Full path of the current log file.</summary>
    public string FilePath => _sink.FilePath;

    /// <summary>
    /// Applies new logging settings. Called after a successful configuration reload; the
    /// file stays open and only the filter changes.
    /// </summary>
    public void ApplySettings(ConfigLogging settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _logger.MinimumLevel = LogLevels.FromConfig(settings.Level);
    }

    /// <summary>Writes the startup line, including the active level.</summary>
    public void WriteStartup()
    {
        WriteLifecycle(
            "Application started (log level: " + LogLevels.ToWireName(_logger.MinimumLevel) + ").",
            "startup");
    }

    /// <summary>
    /// Writes the reload line after a successful configuration reload. The hotkey state is the
    /// one the caller observed after starting the listener, so the line cannot claim hotkeys are
    /// active when they failed to start.
    /// </summary>
    public void WriteReload(int triggerCount, bool hotkeysRunning)
    {
        WriteLifecycle(
            "Configuration reloaded (log level: " + LogLevels.ToWireName(_logger.MinimumLevel)
                + ", configured triggers: " + triggerCount
                + ", hotkeys running: " + (hotkeysRunning ? "yes" : "no") + ").",
            "reload");
    }

    /// <summary>Writes the shutdown line, then flushes and closes the file.</summary>
    public void Shutdown()
    {
        WriteLifecycle("Application stopped; flushing the log.", "shutdown");
        Dispose();
    }

    /// <summary>
    /// Writes a lifecycle event regardless of the configured minimum level.
    /// </summary>
    /// <remarks>
    /// Startup, reload, and shutdown lines are evidence, not diagnostic noise: they are how a
    /// reader knows which configuration and level produced the rest of the file. They are written
    /// straight to the sink at <see cref="LogLevel.Information"/> so raising the level to warn or
    /// error — including the reload that raises it, before this line is written — cannot drop
    /// them or leave the file missing entirely.
    /// </remarks>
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

    /// <inheritdoc />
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
