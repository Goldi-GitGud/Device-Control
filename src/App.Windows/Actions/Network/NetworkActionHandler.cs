using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Network;

public sealed class NetworkActionHandler : IActionHandler
{
    public const string MechanismName = "device-disable";

    public const string WifiOffActionId = "wifi.off";

    public const string WifiOnActionId = "wifi.on";

    public const string WifiToggleActionId = "wifi.toggle";

    public const string EthernetOffActionId = "ethernet.off";

    public const string EthernetOnActionId = "ethernet.on";

    public const string EthernetToggleActionId = "ethernet.toggle";

    public static IReadOnlyList<string> ActionIds { get; } = Array.AsReadOnly(
        new[]
        {
            WifiOffActionId,
            WifiOnActionId,
            WifiToggleActionId,
            EthernetOffActionId,
            EthernetOnActionId,
            EthernetToggleActionId,
        });

    private readonly IPrivilegedActionChannel _channel;

    public NetworkActionHandler(IPrivilegedActionChannel channel)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
    }

    public string Mechanism => MechanismName;

    public static bool Handles(string? actionId) =>
        ConfigActionCatalog.TryParseDeviceAction(actionId, out var device, out _)
        && (device == ConfigDeviceKind.Wifi || device == ConfigDeviceKind.Ethernet);

    public ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (!Handles(context.ActionId))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                "NETWORK action '" + context.ActionId + "' is not handled by device-disable.",
                "Only wifi.off, wifi.on, wifi.toggle, ethernet.off, ethernet.on, and ethernet.toggle reach this handler."));
        }

        return _channel.ExecuteAsync(
            context.ActionId,
            context.Trigger,
            new IpcActionExecutionOptions(TargetDevice: context.TargetDevice),
            cancellationToken);
    }
}
