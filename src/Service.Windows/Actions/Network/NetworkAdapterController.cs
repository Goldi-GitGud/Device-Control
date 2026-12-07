using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using DeviceControl.Core.Logging;
using DeviceControl.Windows.Devices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.Service.Windows.Actions.Network;

public sealed class NetworkAdapterController : INetworkAdapterController
{
    internal static readonly TimeSpan VerificationWindow = TimeSpan.FromSeconds(5);

    internal static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    internal static readonly TimeSpan RecoveryWindow = TimeSpan.FromSeconds(5);

    internal static readonly TimeSpan RecoveryPollInterval = TimeSpan.FromMilliseconds(200);

    internal static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(12);

    private readonly ILogger _logger;

    public NetworkAdapterController(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IReadOnlyList<NetworkAdapter> Enumerate()
    {
        var interfacesById = QueryInterfacesByGuid();
        var devices = new List<NetworkAdapter>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var classGuid = SetupApiNativeMethods.GuidDevClassNet;
        using var set = SetupApiNativeMethods.SetupDiGetClassDevs(
            ref classGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            SetupApiNativeMethods.DigcfPresent);

        if (set.IsInvalid)
        {
            _logger.Warning(
                "Network adapter enumeration failed (SetupDiGetClassDevs "
                    + Marshal.GetLastWin32Error() + ").",
                "network.enumerate_failed");
            return devices;
        }

        for (uint index = 0; ; index++)
        {
            var info = new SetupApiNativeMethods.SpDevinfoData
            {
                Size = (uint)Marshal.SizeOf<SetupApiNativeMethods.SpDevinfoData>(),
            };

            if (!SetupApiNativeMethods.SetupDiEnumDeviceInfo(set, index, ref info))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != SetupApiNativeMethods.ErrorNoMoreItems)
                {
                    _logger.Warning(
                        "Network adapter enumeration stopped after " + index
                            + " device(s) (SetupDiEnumDeviceInfo " + error + ").",
                        "network.enumerate_failed");
                }

                break;
            }

            var instanceId = SetupApiNativeMethods.ReadInstanceId(set, ref info);
            if (instanceId is null || !seen.Add(instanceId))
            {
                continue;
            }

            if (!TryReadDriverMetadata(
                    set,
                    ref info,
                    out var family,
                    out var netCfgInstanceId))
            {
                continue;
            }

            var isActive = netCfgInstanceId is Guid cfgGuid
                && interfacesById.TryGetValue(cfgGuid, out var nic)
                && IsInterfaceActive(nic);

            var description = SetupApiNativeMethods.ReadStringProperty(set, ref info, SetupApiNativeMethods.SpdrpFriendlyName)
                ?? SetupApiNativeMethods.ReadStringProperty(set, ref info, SetupApiNativeMethods.SpdrpDeviceDesc);

            devices.Add(new NetworkAdapter
            {
                InstanceId = instanceId,
                Description = description,
                Family = family,
                NetCfgInstanceId = netCfgInstanceId,
                IsActive = isActive,
            });
        }

        devices.Sort(static (left, right) =>
            string.Compare(left.InstanceId, right.InstanceId, StringComparison.OrdinalIgnoreCase));

        return devices;
    }

    public NetworkAdapterState ReadState(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        var locate = SetupApiNativeMethods.CmLocateDevNode(
            out var deviceInstance,
            instanceId,
            SetupApiNativeMethods.CmLocateDevnodeNormal);

        if (locate != SetupApiNativeMethods.CrSuccess)
        {
            _logger.Debug(
                "Network adapter state could not be located for " + instanceId
                    + " (CM_Locate_DevNode " + locate + ").",
                "network.state_unavailable");
            return NetworkAdapterState.Unknown;
        }

        var status = SetupApiNativeMethods.CmGetDevNodeStatus(
            out var nodeStatus,
            out var problemNumber,
            deviceInstance,
            0);

        if (status != SetupApiNativeMethods.CrSuccess)
        {
            _logger.Debug(
                "Network adapter state could not be read for " + instanceId
                    + " (CM_Get_DevNode_Status " + status + ").",
                "network.state_unavailable");
            return NetworkAdapterState.Unknown;
        }

        if ((nodeStatus & SetupApiNativeMethods.DnHasProblem) != 0)
        {
            return problemNumber == SetupApiNativeMethods.CmProbDisabled
                ? NetworkAdapterState.Disabled
                : NetworkAdapterState.Unknown;
        }

        return (nodeStatus & SetupApiNativeMethods.DnStarted) != 0
            ? NetworkAdapterState.Enabled
            : NetworkAdapterState.Unknown;
    }

    public async ValueTask<NetworkAdapterChange> SetEnabledAsync(
        string instanceId,
        bool enabled,
        CancellationToken cancellationToken)
    {
        var result = await PnputilRunner.SetDeviceEnabledAsync(
            instanceId,
            enabled,
            CommandTimeout,
            cancellationToken).ConfigureAwait(false);

        return new NetworkAdapterChange
        {
            Started = result.Started,
            TimedOut = result.TimedOut,
            ExitCode = result.ExitCode,
            Detail = result.Detail,
        };
    }

    public async ValueTask<NetworkAdapterState> WaitForStateAsync(
        string instanceId,
        NetworkAdapterState expected,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        var deadline = DateTime.UtcNow + VerificationWindow;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var observed = ReadState(instanceId);

            if (observed == expected || DateTime.UtcNow >= deadline)
            {
                return observed;
            }

            await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask<NetworkRecoveryCheck> WaitForRecoveryAsync(
        NetworkAdapter adapter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(adapter);

        var targetId = adapter.NetCfgInstanceId;
        if (targetId is null)
        {
            return new NetworkRecoveryCheck
            {
                IsLinkUp = false,
                HasDefaultGateway = false,
                HasDnsServers = false,
                Detail = "network interface GUID unavailable for recovery check",
            };
        }

        var deadline = DateTime.UtcNow + RecoveryWindow;
        NetworkRecoveryCheck? lastObserved = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            lastObserved = ProbeInterfaceRecovery(targetId.Value);
            if (lastObserved.IsRecovered || DateTime.UtcNow >= deadline)
            {
                return lastObserved;
            }

            await Task.Delay(RecoveryPollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    internal static bool IsEligibleNetworkInterface(NetworkInterface nic) =>
        nic.NetworkInterfaceType is not (
            NetworkInterfaceType.Loopback
            or NetworkInterfaceType.Tunnel
            or NetworkInterfaceType.Ppp
            or NetworkInterfaceType.Slip);

    internal static bool IsInterfaceActive(NetworkInterface nic)
    {
        if (!IsEligibleNetworkInterface(nic) || nic.OperationalStatus != OperationalStatus.Up)
        {
            return false;
        }

        try
        {
            var properties = nic.GetIPProperties();
            return HasNonApipaUnicastOrGateway(properties);
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    internal static bool HasNonApipaUnicastOrGateway(IPInterfaceProperties properties)
    {
        foreach (var gateway in properties.GatewayAddresses)
        {
            if (IsUsableRemoteAddress(gateway.Address))
            {
                return true;
            }
        }

        foreach (var unicast in properties.UnicastAddresses)
        {
            if (IsUsableUnicastAddress(unicast.Address))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsApipaAddress(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        Span<byte> bytes = stackalloc byte[4];
        return address.TryWriteBytes(bytes, out var written)
            && written == 4
            && bytes[0] == 169
            && bytes[1] == 254;
    }

    private NetworkRecoveryCheck ProbeInterfaceRecovery(Guid netCfgInstanceId)
    {
        var interfaces = QueryInterfacesByGuid();
        if (!interfaces.TryGetValue(netCfgInstanceId, out var nic))
        {
            return new NetworkRecoveryCheck
            {
                IsLinkUp = false,
                HasDefaultGateway = false,
                HasDnsServers = false,
                Detail = "network interface not visible yet",
            };
        }

        var status = nic.OperationalStatus;
        if (status != OperationalStatus.Up)
        {
            return new NetworkRecoveryCheck
            {
                IsLinkUp = false,
                HasDefaultGateway = false,
                HasDnsServers = false,
                Detail = "link not up (" + status + ")",
            };
        }

        var hasGateway = false;
        var hasDns = false;

        try
        {
            var ipProps = nic.GetIPProperties();
            foreach (var gateway in ipProps.GatewayAddresses)
            {
                if (IsUsableRemoteAddress(gateway.Address))
                {
                    hasGateway = true;
                    break;
                }
            }

            foreach (var dns in ipProps.DnsAddresses)
            {
                if (IsUsableRemoteAddress(dns))
                {
                    hasDns = true;
                    break;
                }
            }
        }
        catch (NetworkInformationException exception)
        {
            return new NetworkRecoveryCheck
            {
                IsLinkUp = true,
                HasDefaultGateway = false,
                HasDnsServers = false,
                Detail = "link up, IP properties unavailable: " + exception.Message,
            };
        }

        var detail = (hasGateway, hasDns) switch
        {
            (true, true) => "link up, default gateway and DNS ready",
            (true, false) => "link up without DNS servers",
            (false, true) => "link up without default gateway",
            (false, false) => "link up without default gateway or DNS",
        };

        return new NetworkRecoveryCheck
        {
            IsLinkUp = true,
            HasDefaultGateway = hasGateway,
            HasDnsServers = hasDns,
            Detail = detail,
        };
    }

    private Dictionary<Guid, NetworkInterface> QueryInterfacesByGuid()
    {
        var map = new Dictionary<Guid, NetworkInterface>();
        NetworkInterface[] all;

        try
        {
            all = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException exception)
        {
            _logger.Warning(
                "NetworkInterface query failed: " + exception.Message,
                "network.interface_query_failed");
            return map;
        }

        foreach (var nic in all)
        {
            if (!IsEligibleNetworkInterface(nic))
            {
                continue;
            }

            if (Guid.TryParse(nic.Id, out var guid))
            {
                map[guid] = nic;
            }
        }

        return map;
    }

    private bool TryReadDriverMetadata(
        SetupApiNativeMethods.SafeDeviceInfoSetHandle set,
        ref SetupApiNativeMethods.SpDevinfoData info,
        out NetworkAdapterFamily family,
        out Guid? netCfgInstanceId)
    {
        family = default;
        netCfgInstanceId = null;

        var hKey = SetupApiNativeMethods.SetupDiOpenDevRegKey(
            set,
            ref info,
            SetupApiNativeMethods.DicsFlagGlobal,
            0,
            SetupApiNativeMethods.DiregDrv,
            SetupApiNativeMethods.KeyRead);

        if (hKey == IntPtr.Zero || hKey == SetupApiNativeMethods.InvalidHandleValue)
        {
            return false;
        }

        using var safeHandle = new SafeRegistryHandle(hKey, ownsHandle: true);
        using var driverKey = RegistryKey.FromHandle(safeHandle);

        if (!TryReadInt32(driverKey, "Characteristics", out var characteristics)
            || (characteristics & SetupApiNativeMethods.NcfPhysical) == 0)
        {
            return false;
        }

        if (!TryReadInt32(driverKey, "*IfType", out var ifType))
        {
            return false;
        }

        switch (ifType)
        {
            case SetupApiNativeMethods.IfTypeWifi:
                family = NetworkAdapterFamily.Wifi;
                break;
            case SetupApiNativeMethods.IfTypeEthernet:
                family = NetworkAdapterFamily.Ethernet;
                break;
            default:
                return false;
        }

        if (driverKey.GetValue("NetCfgInstanceId") is string rawGuid
            && Guid.TryParse(rawGuid, out var parsedGuid))
        {
            netCfgInstanceId = parsedGuid;
        }

        return true;
    }

    private static bool TryReadInt32(RegistryKey key, string valueName, out int result)
    {
        var raw = key.GetValue(valueName);
        switch (raw)
        {
            case int intValue:
                result = intValue;
                return true;
            case long longValue:
                result = unchecked((int)longValue);
                return true;
            case string stringValue when int.TryParse(stringValue.Trim(), out var parsed):
                result = parsed;
                return true;
            default:
                result = 0;
                return false;
        }
    }

    private static bool IsUsableUnicastAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => !address.Equals(IPAddress.Any) && !IsApipaAddress(address),
            AddressFamily.InterNetworkV6 => !address.Equals(IPAddress.IPv6Any)
                && !address.Equals(IPAddress.IPv6None)
                && !address.IsIPv6LinkLocal,
            _ => false,
        };
    }

    private static bool IsUsableRemoteAddress(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => !address.Equals(IPAddress.Any),
            AddressFamily.InterNetworkV6 => !address.Equals(IPAddress.IPv6Any)
                && !address.Equals(IPAddress.IPv6None),
            _ => false,
        };
    }
}
