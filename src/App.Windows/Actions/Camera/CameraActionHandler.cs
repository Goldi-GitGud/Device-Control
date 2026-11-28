using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Camera;

/// <summary>
/// The app's half of the camera cut: it forwards <c>camera.off</c>, <c>camera.on</c>, and
/// <c>camera.toggle</c> to the service, which owns the L2 device change.
/// </summary>
/// <remarks>
/// <para>
/// <b>No local fallback.</b> Camera L2 runs only in session 0; a standard user cannot disable the
/// device node. If the service is missing, the action fails with that reason instead of trying a
/// weaker mechanism that was proven ineffective (camera L1 consent deny).
/// </para>
/// <para>
/// <b>No local record.</b> The service records the devices it disabled before it answers, so
/// sending a second <c>record</c> from the app would create two owners for one undo.
/// </para>
/// <para>
/// <b>One handler for three ids.</b> Sharing the instance keeps the service queue and the
/// dispatcher's camera device key aligned: two camera requests can never race each other.
/// </para>
/// </remarks>
public sealed class CameraActionHandler : IActionHandler
{
    /// <summary>The stable mechanism label reported to the dispatcher and the tray.</summary>
    public const string MechanismName = "device-disable";

    /// <summary>The camera-off action id.</summary>
    public const string OffActionId = "camera.off";

    /// <summary>The camera-on action id.</summary>
    public const string OnActionId = "camera.on";

    /// <summary>The camera-toggle action id.</summary>
    public const string ToggleActionId = "camera.toggle";

    private readonly IPrivilegedActionChannel _channel;

    /// <summary>Creates the handler over the privileged action channel.</summary>
    public CameraActionHandler(IPrivilegedActionChannel channel)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
    }

    /// <inheritdoc />
    public string Mechanism => MechanismName;

    /// <summary>True when <paramref name="actionId"/> belongs to the camera family.</summary>
    public static bool Handles(string? actionId) =>
        ConfigActionCatalog.TryParseDeviceAction(actionId, out var device, out _)
        && device == ConfigDeviceKind.Camera;

    /// <inheritdoc />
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

        return _channel.ExecuteAsync(context.ActionId, context.Trigger, cancellationToken);
    }
}
