namespace DeviceControl.Service.Windows.Actions.Network;

/// <summary>Physical network adapter families managed at L2.</summary>
public enum NetworkAdapterFamily
{
    /// <summary>Physical IEEE 802.11 wireless LAN adapter (<c>*IfType</c> 71).</summary>
    Wifi = 0,

    /// <summary>Physical IEEE 802.3 Ethernet adapter (<c>*IfType</c> 6).</summary>
    Ethernet = 1,
}

/// <summary>
/// Observed device-node state of one physical network adapter read back from CfgMgr32.
/// </summary>
public enum NetworkAdapterState
{
    /// <summary>Node is missing, has an unexpected problem code, or is neither started nor disabled.</summary>
    Unknown = 0,

    /// <summary>Node is started without a problem (<c>DN_STARTED</c>).</summary>
    Enabled = 1,

    /// <summary>Node has problem code <c>CM_PROB_DISABLED</c> (22).</summary>
    Disabled = 2,
}

/// <summary>One present physical WiFi or Ethernet adapter discovered by SetupAPI.</summary>
public sealed record NetworkAdapter
{
    /// <summary>PnP device instance id, for example <c>PCI\VEN_8086&amp;DEV_51F0\...</c>.</summary>
    public required string InstanceId { get; init; }

    /// <summary>Human-readable adapter description for logs and notifications.</summary>
    public string? Description { get; init; }

    /// <summary>Physical adapter family (<see cref="NetworkAdapterFamily.Wifi"/> or <see cref="NetworkAdapterFamily.Ethernet"/>).</summary>
    public required NetworkAdapterFamily Family { get; init; }

    /// <summary>NDIS <c>NetCfgInstanceId</c> GUID joining the PnP node to <c>NetworkInterface.Id</c>.</summary>
    public Guid? NetCfgInstanceId { get; init; }

    /// <summary>
    /// True when the matching physical <c>NetworkInterface</c> is operationally up with at least
    /// one non-APIPA unicast address or gateway.
    /// </summary>
    public bool IsActive { get; init; }
}

/// <summary>Outcome of launching <c>pnputil</c> for one network adapter.</summary>
/// <remarks>
/// Launch success does not prove the adapter changed state; <see cref="INetworkAdapterController.WaitForStateAsync"/>
/// always decides via CfgMgr32 readback.
/// </remarks>
public sealed record NetworkAdapterChange
{
    /// <summary>True when <c>pnputil</c> started and exited within its timeout.</summary>
    public required bool Started { get; init; }

    /// <summary>Process exit code, or <c>-1</c> when the process failed to start or timed out.</summary>
    public required int ExitCode { get; init; }

    /// <summary>Truncated stdout/stderr or launch failure reason.</summary>
    public string? Detail { get; init; }
}

/// <summary>Post-enable link, default gateway, and DNS readiness observed via <c>NetworkInterface</c>.</summary>
public sealed record NetworkRecoveryCheck
{
    /// <summary>True when the matching <c>NetworkInterface</c> reports <c>OperationalStatus.Up</c>.</summary>
    public required bool IsLinkUp { get; init; }

    /// <summary>True when at least one non-loopback, non-unspecified gateway address is present.</summary>
    public required bool HasDefaultGateway { get; init; }

    /// <summary>True when at least one DNS server address is configured on the interface.</summary>
    public required bool HasDnsServers { get; init; }

    /// <summary>True when link is up with both a default gateway and DNS server addresses.</summary>
    public bool IsRecovered => IsLinkUp && HasDefaultGateway && HasDnsServers;

    /// <summary>Honest human-readable summary of link, route, and DNS readiness.</summary>
    public string? Detail { get; init; }

    /// <summary>Returns <see cref="Detail"/> or a concise readiness description.</summary>
    public string Describe() =>
        Detail ?? (IsLinkUp, HasDefaultGateway, HasDnsServers) switch
        {
            (false, _, _) => "link not up",
            (true, true, true) => "link up, default gateway and DNS ready",
            (true, true, false) => "link up without DNS servers",
            (true, false, true) => "link up without default gateway",
            (true, false, false) => "link up without default gateway or DNS",
        };
}

/// <summary>OS boundary for physical network adapter discovery, state changes, and verification.</summary>
public interface INetworkAdapterController
{
    /// <summary>Lists all present physical WiFi and Ethernet adapters.</summary>
    IReadOnlyList<NetworkAdapter> Enumerate();

    /// <summary>Reads the current PnP node state for <paramref name="instanceId"/>.</summary>
    NetworkAdapterState ReadState(string instanceId);

    /// <summary>Starts <c>pnputil</c> to enable or disable <paramref name="instanceId"/>.</summary>
    ValueTask<NetworkAdapterChange> SetEnabledAsync(
        string instanceId,
        bool enabled,
        CancellationToken cancellationToken);

    /// <summary>Polls <see cref="ReadState"/> until <paramref name="expected"/> is observed or the window expires.</summary>
    ValueTask<NetworkAdapterState> WaitForStateAsync(
        string instanceId,
        NetworkAdapterState expected,
        CancellationToken cancellationToken);

    /// <summary>Polls <c>NetworkInterface</c> after enable for link-up, gateway route, and DNS readiness.</summary>
    ValueTask<NetworkRecoveryCheck> WaitForRecoveryAsync(
        NetworkAdapter adapter,
        CancellationToken cancellationToken);
}

/// <summary>Canonical state labels shared between action results and recovery details.</summary>
public static class NetworkAdapterStates
{
    /// <summary>Label for <see cref="NetworkAdapterState.Unknown"/>.</summary>
    public const string Unknown = "unknown";

    /// <summary>Label for <see cref="NetworkAdapterState.Enabled"/>.</summary>
    public const string Enabled = "enabled";

    /// <summary>Label for <see cref="NetworkAdapterState.Disabled"/>.</summary>
    public const string Disabled = "disabled";

    /// <summary>Maps a <see cref="NetworkAdapterState"/> value to its lowercase vocabulary label.</summary>
    public static string Describe(NetworkAdapterState state) =>
        state switch
        {
            NetworkAdapterState.Enabled => Enabled,
            NetworkAdapterState.Disabled => Disabled,
            _ => Unknown,
        };
}
