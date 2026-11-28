using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Network;

/// <summary>
/// The app's half of the network cuts: it forwards <c>wifi.off</c>, <c>wifi.on</c>,
/// <c>wifi.toggle</c>, <c>ethernet.off</c>, <c>ethernet.on</c>, and <c>ethernet.toggle</c>
/// to the service, which owns the L2 device change and recovery state recording.
/// </summary>
/// <remarks>
/// <para>
/// <b>No local fallback.</b> Network L2 runs only in session 0; a standard user cannot disable
/// physical adapter device nodes. If the service is missing, the action fails with that reason.
/// </para>
/// <para>
/// <b>No local record.</b> The service records the adapters it disabled before it answers, so
/// sending a second <c>record</c> from the app would create two owners for one undo.
/// </para>
/// </remarks>
public sealed class NetworkActionHandler : IActionHandler
{
    /// <summary>The stable mechanism label reported to the dispatcher and the tray.</summary>
    public const string MechanismName = "device-disable";

    /// <summary>The WiFi-off action id.</summary>
    public const string WifiOffActionId = "wifi.off";

    /// <summary>The WiFi-on action id.</summary>
    public const string WifiOnActionId = "wifi.on";

    /// <summary>The WiFi-toggle action id.</summary>
    public const string WifiToggleActionId = "wifi.toggle";

    /// <summary>The Ethernet-off action id.</summary>
    public const string EthernetOffActionId = "ethernet.off";

    /// <summary>The Ethernet-on action id.</summary>
    public const string EthernetOnActionId = "ethernet.on";

    /// <summary>The Ethernet-toggle action id.</summary>
    public const string EthernetToggleActionId = "ethernet.toggle";

    /// <summary>All built-in network action ids handled by this forwarder.</summary>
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

    /// <summary>Creates the handler over the privileged action channel.</summary>
    public NetworkActionHandler(IPrivilegedActionChannel channel)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
    }

    /// <inheritdoc />
    public string Mechanism => MechanismName;

    /// <summary>True when <paramref name="actionId"/> belongs to the WiFi or Ethernet family.</summary>
    public static bool Handles(string? actionId) =>
        ConfigActionCatalog.TryParseDeviceAction(actionId, out var device, out _)
        && (device == ConfigDeviceKind.Wifi || device == ConfigDeviceKind.Ethernet);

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
                "NETWORK action '" + context.ActionId + "' is not handled by device-disable.",
                "Only wifi.off, wifi.on, wifi.toggle, ethernet.off, ethernet.on, and ethernet.toggle reach this handler."));
        }

        return _channel.ExecuteAsync(context.ActionId, context.Trigger, cancellationToken);
    }
}
