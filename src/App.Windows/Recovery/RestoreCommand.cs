using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Logging;

namespace DeviceControl.App.Windows.Recovery;

/// <summary>
/// The one-shot <c>--restore</c> command: asks the service to put everything back and exits,
/// without creating a tray and without touching the single-instance guard.
/// </summary>
/// <remarks>
/// <para>
/// Restore belongs to the service (decision 10), so the CLI sends the same <c>restore</c>
/// operation the tray does (decision 13). It deliberately does not signal or start the tray:
/// the app may be running and the service is the only party that should undo its changes.
/// </para>
/// <para>
/// No structured log is created for this one-shot command: the outcome is reported through
/// <see cref="Startup.TrayDiagnostics"/> and the process exit code.
/// </para>
/// </remarks>
public static class RestoreCommand
{
    /// <summary>Runs one restore request over the production pipe.</summary>
    /// <param name="clientOptions">Pipe name and timeouts; defaults are production values.</param>
    /// <param name="cancellationToken">Caller budget for connect and request.</param>
    public static async ValueTask<RecoveryRestoreOutcome> RunAsync(
        IpcClientOptions? clientOptions = null,
        CancellationToken cancellationToken = default)
    {
        var options = clientOptions ?? IpcClientOptions.Default;
        using var logger = new StructuredLogger(new DiscardLogSink(), LogLevel.Off);
        await using var client = new IpcClient(options, logger);

        return await RecoveryWire.RestoreAsync(client, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A sink that is never written to because the logger level is <see cref="LogLevel.Off"/>.</summary>
    private sealed class DiscardLogSink : ILogSink
    {
        public void Write(LogEntry entry)
        {
        }

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }
}
