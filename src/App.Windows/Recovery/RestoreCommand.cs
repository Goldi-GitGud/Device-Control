using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Logging;

namespace DeviceControl.App.Windows.Recovery;

public static class RestoreCommand
{
    public static async ValueTask<RecoveryRestoreOutcome> RunAsync(
        IpcClientOptions? clientOptions = null,
        CancellationToken cancellationToken = default)
    {
        var options = clientOptions ?? IpcClientOptions.Default;
        using var logger = new StructuredLogger(new DiscardLogSink(), LogLevel.Off);
        await using var client = new IpcClient(options, logger);

        return await RecoveryWire.RestoreAsync(client, cancellationToken).ConfigureAwait(false);
    }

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
