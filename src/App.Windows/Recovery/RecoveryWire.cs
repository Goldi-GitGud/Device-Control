using System.Text.Json;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Ipc;

namespace DeviceControl.App.Windows.Recovery;

internal static class RecoveryWire
{
    internal static ValueTask<RecoveryRestoreOutcome> RestoreAsync(
        IpcClient client,
        CancellationToken cancellationToken) =>
        RestoreAsync(client, IpcRestoreMode.ManualForceAll, cancellationToken);

    internal static async ValueTask<RecoveryRestoreOutcome> RestoreAsync(
        IpcClient client,
        IpcRestoreMode mode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);

        try
        {
            JsonElement? payload = mode == IpcRestoreMode.ManualForceAll
                ? null
                : JsonSerializer.SerializeToElement(
                    new IpcRestorePayload { Mode = mode },
                    IpcJson.Options);

            var result = await client
                .RequestAsync(
                    IpcOperations.Restore,
                    payload: payload,
                    cancellationToken: cancellationToken,
                    requestTimeout: client.Options.RestoreRequestTimeout,
                    bypassBackoff: true)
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
                restored.RefusalReason,
                restored.Persisted);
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
