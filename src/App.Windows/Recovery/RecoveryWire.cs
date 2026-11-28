using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Ipc;

namespace DeviceControl.App.Windows.Recovery;

/// <summary>
/// The request/response shapes shared by the long-running reporter and the one-shot CLI.
/// </summary>
/// <remarks>
/// Keeping the restore call in one place means a manual restore from the tray and a manual
/// restore from <c>--restore</c> cannot drift into reading the answer differently. Both get the
/// same strict payload read and the same honest outcome.
/// </remarks>
internal static class RecoveryWire
{
    /// <summary>Asks the service to restore every recorded entry.</summary>
    /// <param name="client">The connected (or connectable) IPC client.</param>
    /// <param name="cancellationToken">Caller budget.</param>
    internal static async ValueTask<RecoveryRestoreOutcome> RestoreAsync(
        IpcClient client,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);

        try
        {
            var result = await client
                .RequestAsync(
                    IpcOperations.Restore,
                    payload: null,
                    cancellationToken: cancellationToken,
                    requestTimeout: client.Options.RestoreRequestTimeout)
                .ConfigureAwait(false);

            if (!result.IsSuccess)
            {
                return RecoveryRestoreOutcome.Unavailable(DescribeFailure(result));
            }

            if (!IpcPayload.TryRead(
                    result.Response!.Payload,
                    out IpcRestoreResultPayload? restored,
                    out var problem))
            {
                return RecoveryRestoreOutcome.Unavailable(
                    "The service answered with an unreadable restore result: " + problem);
            }

            return RecoveryRestoreOutcome.FromCounts(
                restored!.Restored,
                restored.Skipped,
                restored.Failed,
                restored.Remaining,
                restored.RefusalReason);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return RecoveryRestoreOutcome.Unavailable("Timed out waiting for the service to restore.");
        }
        catch (Exception exception)
        {
            return RecoveryRestoreOutcome.Unavailable(
                exception.GetType().Name + ": " + exception.Message);
        }
    }

    /// <summary>One line describing why a request did not succeed.</summary>
    internal static string DescribeFailure(IpcClientResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.ServiceError is { } error)
        {
            return error.Code + ": " + error.Message;
        }

        return result.FailureMessage ?? "the service did not answer";
    }
}
