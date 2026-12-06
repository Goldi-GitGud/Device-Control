using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions;

public sealed class PortableServiceRequiredHandler : IActionHandler
{
    public const string MechanismName = "portable-service-required";

    public string Mechanism => MechanismName;

    public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var targetLabel = DescribeTarget(context.ActionId);
        return ValueTask.FromResult(ActionHandlerResult.Failed(
            $"{targetLabel} ({context.ActionId}) requires the Device Control Windows service and is unavailable in portable mode.",
            "Portable mode runs without installing the Session 0 LocalSystem service. " +
            "Microphone mute, Bluetooth toggle, Privacy Curtain, OBS privacy scene, audio cues, and local profiles work without the service. " +
            "Install Device Control with its Windows service to control cameras, WiFi, and Ethernet adapters."));
    }

    private static string DescribeTarget(string actionId)
    {
        if (ConfigActionCatalog.IsVirtualCameraAction(actionId))
        {
            return "PnP virtual camera driver control";
        }

        if (ConfigActionCatalog.TryParseDeviceAction(actionId, out var device, out _))
        {
            return device switch
            {
                ConfigDeviceKind.Camera => "Camera control",
                ConfigDeviceKind.Wifi => "WiFi control",
                ConfigDeviceKind.Ethernet => "Ethernet control",
                _ => "Hardware device control",
            };
        }

        return "This hardware action";
    }
}
