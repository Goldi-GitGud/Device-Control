using DeviceControl.Core.Actions;
using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.Actions.Camera;
using DeviceControl.Service.Windows.Actions.Network;

namespace DeviceControl.Service.Windows.Actions;

public sealed class DeviceActionExecutor : IActionCommandExecutor
{
    private readonly CameraDeviceActionHandler _camera;
    private readonly NetworkDeviceActionHandler? _network;
    private readonly ILogger _logger;

    public DeviceActionExecutor(CameraDeviceActionHandler camera, ILogger logger)
        : this(camera, network: null, logger)
    {
    }

    public DeviceActionExecutor(
        CameraDeviceActionHandler camera,
        NetworkDeviceActionHandler? network,
        ILogger logger)
    {
        _camera = camera ?? throw new ArgumentNullException(nameof(camera));
        _network = network;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool CanExecute(string actionId) =>
        CameraDeviceActionHandler.Handles(actionId)
        || (_network is not null && NetworkDeviceActionHandler.Handles(actionId));

    public async ValueTask<ActionCommandOutcome> ExecuteAsync(
        ActionCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        ActionHandlerResult result;
        string mechanism;

        if (CameraDeviceActionHandler.Handles(command.ActionId))
        {
            mechanism = CameraDeviceActionHandler.MechanismName;
            result = await _camera
                .ExecuteAsync(command, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (_network is not null && NetworkDeviceActionHandler.Handles(command.ActionId))
        {
            mechanism = NetworkDeviceActionHandler.MechanismName;
            result = await _network
                .ExecuteAsync(command, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            // The router checks CanExecute first; reaching this arm is a composition bug, not a
            // device condition, so it is thrown and reported as Internal rather than as Failed.
            throw new InvalidOperationException(
                "No privileged handler owns action '" + command.ActionId + "'.");
        }

        _logger.Info(
            "Privileged action " + command.ActionId + " (trigger " + command.Trigger + ", caller "
                + command.Caller + ") -> " + result.Status
                + ", verified: " + (result.VerifiedState ?? "unavailable")
                + (result.Message is null ? string.Empty : ", " + result.Message),
            "action.executed");

        return new ActionCommandOutcome
        {
            Mechanism = mechanism,
            Result = result,
        };
    }
}
