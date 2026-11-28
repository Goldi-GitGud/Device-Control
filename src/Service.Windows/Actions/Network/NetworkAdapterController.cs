using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using DeviceControl.Core.Logging;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.Service.Windows.Actions.Network;

/// <summary>
/// Real physical network adapter operations: SetupAPI <c>GUID_DEVCLASS_NET</c> + driver registry
/// discovery joined with <see cref="NetworkInterface"/>, CfgMgr32 readback, <c>pnputil</c>
/// disable/enable, and post-enable link/route/DNS recovery verification.
/// </summary>
public sealed class NetworkAdapterController : INetworkAdapterController
{
    /// <summary>How long a PnP state change may take to appear in <c>CM_Get_DevNode_Status</c>.</summary>
    internal static readonly TimeSpan VerificationWindow = TimeSpan.FromSeconds(5);

    /// <summary>How often node status is polled inside <see cref="WaitForStateAsync"/>.</summary>
    internal static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>How long <see cref="WaitForRecoveryAsync"/> polls for link, gateway, and DNS readiness.</summary>
    internal static readonly TimeSpan RecoveryWindow = TimeSpan.FromSeconds(5);

    /// <summary>How often <see cref="NetworkInterface"/> is polled inside <see cref="WaitForRecoveryAsync"/>.</summary>
    internal static readonly TimeSpan RecoveryPollInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>Budget for one <c>pnputil</c> invocation.</summary>
    internal static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Pinned path to Windows' built-in <c>pnputil.exe</c> inside System32.</summary>
    internal static readonly string PnputilExecutablePath =
        Path.Combine(Environment.SystemDirectory, "pnputil.exe");

    private const int MaximumDetailLength = 500;
    private const int MaximumInstanceIdLength = 512;

    private readonly ILogger _logger;

    /// <summary>Creates the controller over the service log.</summary>
    public NetworkAdapterController(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public IReadOnlyList<NetworkAdapter> Enumerate()
    {
        var interfacesById = QueryInterfacesByGuid();
        var devices = new List<NetworkAdapter>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var classGuid = NetworkNativeMethods.GuidDevClassNet;
        var set = NetworkNativeMethods.SetupDiGetClassDevs(
            ref classGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            NetworkNativeMethods.DigcfPresent);

        if (set == NetworkNativeMethods.InvalidHandleValue)
        {
            _logger.Warning(
                "Network adapter enumeration failed (SetupDiGetClassDevs "
                    + Marshal.GetLastWin32Error() + ").",
                "network.enumerate_failed");
            return devices;
        }

        try
        {
            for (uint index = 0; ; index++)
            {
                var info = new NetworkNativeMethods.SpDevinfoData
                {
                    Size = (uint)Marshal.SizeOf<NetworkNativeMethods.SpDevinfoData>(),
                };

                if (!NetworkNativeMethods.SetupDiEnumDeviceInfo(set, index, ref info))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error != NetworkNativeMethods.ErrorNoMoreItems)
                    {
                        _logger.Warning(
                            "Network adapter enumeration stopped after " + index
                                + " device(s) (SetupDiEnumDeviceInfo " + error + ").",
                            "network.enumerate_failed");
                    }

                    break;
                }

                var instanceId = ReadInstanceId(set, ref info);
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

                var description = ReadStringProperty(set, ref info, NetworkNativeMethods.SpdrpFriendlyName)
                    ?? ReadStringProperty(set, ref info, NetworkNativeMethods.SpdrpDeviceDesc);

                devices.Add(new NetworkAdapter
                {
                    InstanceId = instanceId,
                    Description = description,
                    Family = family,
                    NetCfgInstanceId = netCfgInstanceId,
                    IsActive = isActive,
                });
            }
        }
        finally
        {
            _ = NetworkNativeMethods.SetupDiDestroyDeviceInfoList(set);
        }

        devices.Sort(static (left, right) =>
            string.Compare(left.InstanceId, right.InstanceId, StringComparison.OrdinalIgnoreCase));

        return devices;
    }

    /// <inheritdoc />
    public NetworkAdapterState ReadState(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        var locate = NetworkNativeMethods.CmLocateDevNode(
            out var deviceInstance,
            instanceId,
            NetworkNativeMethods.CmLocateDevnodeNormal);

        if (locate != NetworkNativeMethods.CrSuccess)
        {
            _logger.Debug(
                "Network adapter state could not be located for " + instanceId
                    + " (CM_Locate_DevNode " + locate + ").",
                "network.state_unavailable");
            return NetworkAdapterState.Unknown;
        }

        var status = NetworkNativeMethods.CmGetDevNodeStatus(
            out var nodeStatus,
            out var problemNumber,
            deviceInstance,
            0);

        if (status != NetworkNativeMethods.CrSuccess)
        {
            _logger.Debug(
                "Network adapter state could not be read for " + instanceId
                    + " (CM_Get_DevNode_Status " + status + ").",
                "network.state_unavailable");
            return NetworkAdapterState.Unknown;
        }

        if ((nodeStatus & NetworkNativeMethods.DnHasProblem) != 0)
        {
            return problemNumber == NetworkNativeMethods.CmProbDisabled
                ? NetworkAdapterState.Disabled
                : NetworkAdapterState.Unknown;
        }

        return (nodeStatus & NetworkNativeMethods.DnStarted) != 0
            ? NetworkAdapterState.Enabled
            : NetworkAdapterState.Unknown;
    }

    /// <inheritdoc />
    public async ValueTask<NetworkAdapterChange> SetEnabledAsync(
        string instanceId,
        bool enabled,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        // ArgumentList prevents an instance id containing spaces or quotes from altering flags.
        var startInfo = new ProcessStartInfo(PnputilExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in BuildArguments(instanceId, enabled))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CommandTimeout);

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                return new NetworkAdapterChange
                {
                    Started = false,
                    ExitCode = -1,
                    Detail = "pnputil could not be started",
                };
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new NetworkAdapterChange
            {
                Started = false,
                ExitCode = -1,
                Detail = "pnputil could not be started: " + exception.Message,
            };
        }

        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);

        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            return new NetworkAdapterChange
            {
                Started = false,
                ExitCode = -1,
                Detail = "pnputil did not finish within "
                    + CommandTimeout.TotalSeconds + " seconds",
            };
        }

        var output = await ReadQuietlyAsync(stdout).ConfigureAwait(false);
        var error = await ReadQuietlyAsync(stderr).ConfigureAwait(false);

        return new NetworkAdapterChange
        {
            Started = true,
            ExitCode = process.ExitCode,
            Detail = DescribeOutput(process.ExitCode, output, error),
        };
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <summary>
    /// Builds the <c>pnputil</c> argument list for one change. Internal so tests can pin flags
    /// without mutating a real adapter.
    /// </summary>
    internal static IReadOnlyList<string> BuildArguments(string instanceId, bool enabled) =>
    [
        enabled ? "/enable-device" : "/disable-device",
        instanceId,
    ];

    /// <summary>
    /// Excludes non-physical <see cref="NetworkInterface"/> types (loopback, tunnel, PPP, SLIP).
    /// </summary>
    internal static bool IsEligibleNetworkInterface(NetworkInterface nic) =>
        nic.NetworkInterfaceType is not (
            NetworkInterfaceType.Loopback
            or NetworkInterfaceType.Tunnel
            or NetworkInterfaceType.Ppp
            or NetworkInterfaceType.Slip);

    /// <summary>
    /// Evaluates whether a <see cref="NetworkInterface"/> is operationally up with at least one
    /// non-APIPA unicast address or usable gateway address.
    /// </summary>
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

    /// <summary>
    /// Returns true when IP properties carry at least one non-APIPA unicast IP or a usable gateway.
    /// </summary>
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

    /// <summary>Returns true when <paramref name="address"/> is an IPv4 APIPA address (<c>169.254.0.0/16</c>).</summary>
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
        IntPtr set,
        ref NetworkNativeMethods.SpDevinfoData info,
        out NetworkAdapterFamily family,
        out Guid? netCfgInstanceId)
    {
        family = default;
        netCfgInstanceId = null;

        var hKey = NetworkNativeMethods.SetupDiOpenDevRegKey(
            set,
            ref info,
            NetworkNativeMethods.DicsFlagGlobal,
            0,
            NetworkNativeMethods.DiregDrv,
            NetworkNativeMethods.KeyRead);

        if (hKey == IntPtr.Zero || hKey == NetworkNativeMethods.InvalidHandleValue)
        {
            return false;
        }

        using var safeHandle = new SafeRegistryHandle(hKey, ownsHandle: true);
        using var driverKey = RegistryKey.FromHandle(safeHandle);

        if (!TryReadInt32(driverKey, "Characteristics", out var characteristics)
            || (characteristics & NetworkNativeMethods.NcfPhysical) == 0)
        {
            return false;
        }

        if (!TryReadInt32(driverKey, "*IfType", out var ifType))
        {
            return false;
        }

        switch (ifType)
        {
            case NetworkNativeMethods.IfTypeWifi:
                family = NetworkAdapterFamily.Wifi;
                break;
            case NetworkNativeMethods.IfTypeEthernet:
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

    private static string? ReadInstanceId(
        IntPtr set,
        ref NetworkNativeMethods.SpDevinfoData info)
    {
        var buffer = new StringBuilder(MaximumInstanceIdLength);

        if (!NetworkNativeMethods.SetupDiGetDeviceInstanceId(
                set,
                ref info,
                buffer,
                buffer.Capacity,
                out _))
        {
            return null;
        }

        var value = buffer.ToString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string? ReadStringProperty(
        IntPtr set,
        ref NetworkNativeMethods.SpDevinfoData info,
        uint property)
    {
        var probed = NetworkNativeMethods.SetupDiGetDeviceRegistryProperty(
            set,
            ref info,
            property,
            out _,
            null,
            0,
            out var requiredSize);

        if ((!probed && Marshal.GetLastWin32Error() != NetworkNativeMethods.ErrorInsufficientBuffer)
            || requiredSize == 0)
        {
            return null;
        }

        var buffer = new byte[requiredSize];
        if (!NetworkNativeMethods.SetupDiGetDeviceRegistryProperty(
                set,
                ref info,
                property,
                out _,
                buffer,
                requiredSize,
                out var written)
            || written == 0)
        {
            return null;
        }

        var value = Encoding.Unicode.GetString(buffer, 0, (int)written).TrimEnd('\0');
        return value.Length == 0 ? null : value;
    }

    private static async ValueTask<string> ReadQuietlyAsync(Task<string> read)
    {
        try
        {
            return await read.ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is OperationCanceledException or ObjectDisposedException)
        {
            return string.Empty;
        }
    }

    private static string DescribeOutput(int exitCode, string stdout, string stderr)
    {
        var text = (stdout + "\n" + stderr).Trim();
        if (text.Length == 0)
        {
            return "exit " + exitCode;
        }

        if (text.Length > MaximumDetailLength)
        {
            text = text[..MaximumDetailLength] + "...";
        }

        return "exit " + exitCode + ": " + text;
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // The process may have exited between the timeout and the kill.
        }
    }
}
