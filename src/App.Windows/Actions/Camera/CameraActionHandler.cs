using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Camera;

public sealed class CameraActionHandler : IActionHandler
{
    public const string MechanismName = "device-disable";

    public const string OffActionId = "camera.off";

    public const string OnActionId = "camera.on";

    public const string ToggleActionId = "camera.toggle";

    private readonly IPrivilegedActionChannel _channel;

    public CameraActionHandler(IPrivilegedActionChannel channel)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
    }

    public string Mechanism => MechanismName;

    public static bool Handles(string? actionId) =>
        ConfigActionCatalog.TryParseDeviceAction(actionId, out var device, out _)
        && device == ConfigDeviceKind.Camera;

    public ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (!Handles(context.ActionId))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                "CAMERA action '" + context.ActionId + "' is not handled by device-disable.",
                "Only camera.off, camera.on, and camera.toggle reach this handler."));
        }

        return _channel.ExecuteAsync(
            context.ActionId,
            context.Trigger,
            new IpcActionExecutionOptions(TargetDevice: context.TargetDevice),
            cancellationToken);
    }
}
