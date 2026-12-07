using System.Text.Json;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;

namespace DeviceControl.App.Windows.Actions;

public readonly record struct IpcActionExecutionOptions(
    string? TargetDevice = null,
    bool PersistOnCleanExit = false,
    bool PersistOnReboot = false);

public interface IPrivilegedActionChannel
{
    ValueTask<ActionHandlerResult> ExecuteAsync(
        string actionId,
        string trigger,
        CancellationToken cancellationToken);

    ValueTask<ActionHandlerResult> ExecuteAsync(
        string actionId,
        string trigger,
        IpcActionExecutionOptions options,
        CancellationToken cancellationToken) =>
        ExecuteAsync(actionId, trigger, cancellationToken);
}

public sealed class IpcActionChannel : IPrivilegedActionChannel
{
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(28);

    private readonly IpcClient? _client;
    private readonly IpcClientOptions? _clientOptions;
    private readonly ILogger _logger;
    private readonly Func<string, IpcActionExecutionOptions>? _optionsResolver;

    public IpcActionChannel(
        IpcClient client,
        ILogger logger,
        Func<string, IpcActionExecutionOptions>? optionsResolver = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _optionsResolver = optionsResolver;
    }

    public IpcActionChannel(
        IpcClientOptions options,
        ILogger logger,
        Func<string, IpcActionExecutionOptions>? optionsResolver = null)
    {
        _clientOptions = (options ?? throw new ArgumentNullException(nameof(options))).WithPersistConnection(false);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _optionsResolver = optionsResolver;
    }

    public ValueTask<ActionHandlerResult> ExecuteAsync(
        string actionId,
        string trigger,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(trigger);

        var resolved = _optionsResolver?.Invoke(actionId) ?? default;
        return ExecuteAsync(actionId, trigger, resolved, cancellationToken);
    }

    public async ValueTask<ActionHandlerResult> ExecuteAsync(
        string actionId,
        string trigger,
        IpcActionExecutionOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(trigger);

        var fallback = _optionsResolver?.Invoke(actionId) ?? default;
        var targetDevice = !string.IsNullOrWhiteSpace(options.TargetDevice)
            ? options.TargetDevice
            : fallback.TargetDevice;
        var persistOnCleanExit = options.PersistOnCleanExit || fallback.PersistOnCleanExit;
        var persistOnReboot = options.PersistOnReboot || fallback.PersistOnReboot;

        var payload = JsonSerializer.SerializeToElement(
            new IpcActionPayload
            {
                ActionId = actionId,
                Trigger = trigger,
                TargetDevice = targetDevice,
                PersistOnCleanExit = persistOnCleanExit,
                PersistOnReboot = persistOnReboot,
            },
            IpcJson.Options);

        IpcClientResult result;
        try
        {
            if (_client is not null)
            {
                result = await _client
                    .RequestAsync(
                        IpcOperations.Action,
                        payload,
                        cancellationToken,
                        RequestTimeout)
                    .ConfigureAwait(false);
            }
            else
            {
                await using var client = new IpcClient(_clientOptions!, _logger);
                result = await client
                    .RequestAsync(
                        IpcOperations.Action,
                        payload,
                        cancellationToken,
                        RequestTimeout)
                    .ConfigureAwait(false);
            }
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
