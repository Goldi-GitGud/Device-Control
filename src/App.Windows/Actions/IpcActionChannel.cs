using System.Text.Json;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;

namespace DeviceControl.App.Windows.Actions;

/// <summary>
/// Sends one built-in device action to the privileged side and returns what it read back.
/// </summary>
/// <remarks>
/// The app names an action id and a trigger; it never names a device. The service resolves its
/// own targets and records what it changed, so nothing here builds a device record.
/// </remarks>
public interface IPrivilegedActionChannel
{
    /// <summary>Executes one built-in device action through the service.</summary>
    ValueTask<ActionHandlerResult> ExecuteAsync(
        string actionId,
        string trigger,
        CancellationToken cancellationToken);
}

/// <summary>
/// The <see cref="IpcOperations.Action"/> client used by handlers whose mechanism runs in
/// session 0.
/// </summary>
/// <remarks>
/// <para>
/// <b>One connection, shared with recovery.</b> The service serves one client connection at a
/// time on purpose, so a second client would wait behind the recovery reporter's live pipe. The
/// tray therefore passes the reporter's client here; the client's own gate serialises an action
/// against a heartbeat without either call tripping over the other.
/// </para>
/// <para>
/// <b>Failure is a result, not an exception.</b> A service that is not installed, a refused
/// action, and a missing readback all become a failed <see cref="ActionHandlerResult"/>, so the
/// dispatcher and the tray report them like any other handler failure.
/// </para>
/// </remarks>
public sealed class IpcActionChannel : IPrivilegedActionChannel
{
    /// <summary>
    /// Budget for one action. The service's own action budget is 10 s; the client waits longer
    /// so it observes the service's typed answer instead of racing it with a shorter timeout.
    /// </summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    private readonly IpcClient _client;
    private readonly ILogger _logger;

    /// <summary>Creates the channel over the shared IPC client.</summary>
    public IpcActionChannel(IpcClient client, ILogger logger)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async ValueTask<ActionHandlerResult> ExecuteAsync(
        string actionId,
        string trigger,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(trigger);

        var payload = JsonSerializer.SerializeToElement(
            new IpcActionPayload { ActionId = actionId, Trigger = trigger },
            IpcJson.Options);

        IpcClientResult result;
        try
        {
            result = await _client
                .RequestAsync(
                    IpcOperations.Action,
                    payload,
                    cancellationToken,
                    RequestTimeout)
                .ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return ActionHandlerResult.Failed(
                actionId + " could not reach the service: it is shutting down.",
                "The IPC client was disposed.");
        }

        if (!result.IsAnswered)
        {
            _logger.Warning(
                "Privileged action " + actionId + " did not reach the service: "
                    + result.FailureMessage,
                "action.unavailable");

            return ActionHandlerResult.Failed(
                actionId + " could not reach the service: " + result.FailureMessage,
                result.Failure?.ToString());
        }

        if (!result.IsSuccess)
        {
            var error = result.ServiceError!;
            _logger.Warning(
                "Privileged action " + actionId + " was refused by the service ("
                    + error.Code + "): " + error.Message,
                "action.refused");

            return ActionHandlerResult.Failed(
                actionId + " was refused by the service: " + error.Message,
                error.Code + (error.Detail is null ? string.Empty : ": " + error.Detail));
        }

        if (!IpcPayload.TryRead(
                result.Response!.Payload,
                out IpcActionResultPayload? outcome,
                out var problem))
        {
            _logger.Error(
                "The service's answer to " + actionId + " could not be read: " + problem,
                "action.malformed_answer");

            return ActionHandlerResult.Failed(
                actionId + " received an answer that could not be read.",
                problem);
        }

        if (outcome!.Status == ActionStatus.Ok && outcome.VerifiedState is null)
        {
            // The handler contract requires a readback for a successful action. An Ok answer
            // without one is not evidence that the device changed.
            return ActionHandlerResult.Failed(
                actionId + " reported success without a verified state.",
                "The service returned no verifiedState.");
        }

        return new ActionHandlerResult
        {
            Status = outcome.Status,
            VerifiedState = outcome.VerifiedState,
            Message = outcome.Message,
            Detail = outcome.Detail,
            Items = outcome.Items
                .Select(item => new ActionItemResult
                {
                    ItemId = item.ItemId,
                    Status = item.Status,
                    VerifiedState = item.VerifiedState,
                    Message = item.Message,
                    Detail = item.Detail,
                })
                .ToArray(),
        };
    }
}
