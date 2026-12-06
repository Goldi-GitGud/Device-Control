namespace DeviceControl.Service.Windows.Actions.Network;

public enum NetworkAdapterFamily
{
    Wifi = 0,

    Ethernet = 1,
}

public enum NetworkAdapterState
{
    Unknown = 0,

    Enabled = 1,

    Disabled = 2,
}

public sealed record NetworkAdapter
{
    public required string InstanceId { get; init; }

    public string? Description { get; init; }

    public required NetworkAdapterFamily Family { get; init; }

    public Guid? NetCfgInstanceId { get; init; }

    public bool IsActive { get; init; }
}

public sealed record NetworkAdapterChange
{
    public required bool Started { get; init; }

    public bool TimedOut { get; init; }

    public required int ExitCode { get; init; }

    public string? Detail { get; init; }
}

public sealed record NetworkRecoveryCheck
{
    public required bool IsLinkUp { get; init; }

    public required bool HasDefaultGateway { get; init; }

    public required bool HasDnsServers { get; init; }

    public bool IsRecovered => IsLinkUp && HasDefaultGateway && HasDnsServers;

    public string? Detail { get; init; }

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

public interface INetworkAdapterController
{
    IReadOnlyList<NetworkAdapter> Enumerate();

    NetworkAdapterState ReadState(string instanceId);

    ValueTask<NetworkAdapterChange> SetEnabledAsync(
        string instanceId,
        bool enabled,
        CancellationToken cancellationToken);

    ValueTask<NetworkAdapterState> WaitForStateAsync(
        string instanceId,
        NetworkAdapterState expected,
        CancellationToken cancellationToken);

    ValueTask<NetworkRecoveryCheck> WaitForRecoveryAsync(
        NetworkAdapter adapter,
        CancellationToken cancellationToken);
}

public static class NetworkAdapterStates
{
    public const string Unknown = "unknown";

    public const string Enabled = "enabled";

    public const string Disabled = "disabled";

    public static string Describe(NetworkAdapterState state) =>
        state switch
        {
            NetworkAdapterState.Enabled => Enabled,
            NetworkAdapterState.Disabled => Disabled,
            _ => Unknown,
        };
}
