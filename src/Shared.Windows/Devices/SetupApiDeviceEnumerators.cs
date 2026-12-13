using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.Windows.Devices;

internal enum SharedCameraNodeStatus
{
    Unknown = 0,
    Enabled = 1,
    Disabled = 2,
    HardwareDisabled = 3,
    Problem = 4,
}

internal sealed record SharedCameraDeviceNode(
    string InstanceId,
    string? FriendlyName,
    string? Description,
    SharedCameraNodeStatus Status,
    uint ProblemNumber);

internal enum SharedNetworkFamily
{
    Wifi = 1,
    Ethernet = 2,
}

internal sealed record SharedPhysicalNetworkAdapter(
    string InstanceId,
    string? FriendlyName,
    string? Description,
    SharedNetworkFamily Family,
    Guid? NetCfgInstanceId,
    SharedCameraNodeStatus Status,
    uint ProblemNumber);

internal static class SetupApiCameraEnumerator
{
    private const string UsbVideoService = "usbvideo";

    internal enum ScanMode
    {
        AllClass = 0,
        UsbVideoOnly = 1,
    }

    internal static IReadOnlyList<SharedCameraDeviceNode> Enumerate(
        bool throwOnError = false,
        Action<string, string>? onWarning = null,
        CancellationToken cancellationToken = default)
    {
        var nodes = new List<SharedCameraDeviceNode>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        AddClass(
            nodes,
            seen,
            SetupApiNativeMethods.GuidDevClassCamera,
            ScanMode.AllClass,
            throwOnError,
            onWarning,
            cancellationToken);

        AddClass(
            nodes,
            seen,
            SetupApiNativeMethods.GuidDevClassImage,
            ScanMode.UsbVideoOnly,
            throwOnError,
            onWarning,
            cancellationToken);

        return nodes;
    }

    internal static (SharedCameraNodeStatus Status, uint ProblemNumber) ReadNodeStatus(uint devInst)
    {
        if (devInst == 0)
        {
            return (SharedCameraNodeStatus.Unknown, 0);
        }

        var result = SetupApiNativeMethods.CmGetDevNodeStatus(
            out var nodeStatus,
            out var problemNumber,
            devInst,
            0);

        if (result != SetupApiNativeMethods.CrSuccess)
        {
            return (SharedCameraNodeStatus.Unknown, 0);
        }

        if ((nodeStatus & SetupApiNativeMethods.DnHasProblem) != 0)
        {
            return problemNumber switch
            {
                SetupApiNativeMethods.CmProbHardwareDisabled => (SharedCameraNodeStatus.HardwareDisabled, problemNumber),
                SetupApiNativeMethods.CmProbDisabled => (SharedCameraNodeStatus.Disabled, problemNumber),
                _ => (SharedCameraNodeStatus.Problem, problemNumber),
            };
        }

        return (nodeStatus & SetupApiNativeMethods.DnStarted) != 0
            ? (SharedCameraNodeStatus.Enabled, 0u)
            : (SharedCameraNodeStatus.Unknown, 0u);
    }

    private static void AddClass(
        List<SharedCameraDeviceNode> nodes,
        HashSet<string> seen,
        Guid classGuid,
        ScanMode mode,
        bool throwOnError,
        Action<string, string>? onWarning,
        CancellationToken cancellationToken)
    {
        using var set = SetupApiNativeMethods.SetupDiGetClassDevs(
            ref classGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            SetupApiNativeMethods.DigcfPresent);

        if (set.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            if (throwOnError)
            {
                throw new Win32Exception(error, $"SetupDiGetClassDevsW failed for class {classGuid}.");
            }

            onWarning?.Invoke(
                $"Camera enumeration failed for class {classGuid} (SetupDiGetClassDevs {error}).",
                "camera.enumerate_failed");
            return;
        }

        for (uint index = 0; ; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var info = new SetupApiNativeMethods.SpDevinfoData
            {
                Size = (uint)Marshal.SizeOf<SetupApiNativeMethods.SpDevinfoData>(),
            };

            if (!SetupApiNativeMethods.SetupDiEnumDeviceInfo(set, index, ref info))
            {
                var error = Marshal.GetLastWin32Error();
                if (error == SetupApiNativeMethods.ErrorNoMoreItems)
                {
                    return;
                }

                if (throwOnError)
                {
                    throw new Win32Exception(error, $"SetupDiEnumDeviceInfo failed for class {classGuid} at index {index}.");
                }

                onWarning?.Invoke(
                    $"Camera enumeration stopped after {index} device(s) for class {classGuid} (SetupDiEnumDeviceInfo {error}).",
                    "camera.enumerate_failed");
                return;
            }

            var instanceId = SetupApiNativeMethods.ReadInstanceId(set, ref info);
            if (instanceId is null || !seen.Add(instanceId))
            {
                continue;
            }

            if (mode == ScanMode.UsbVideoOnly)
            {
                var serviceName = SetupApiNativeMethods.ReadStringProperty(set, ref info, SetupApiNativeMethods.SpdrpService);
                if (!string.Equals(serviceName, UsbVideoService, StringComparison.OrdinalIgnoreCase))
                {
                    seen.Remove(instanceId);
                    continue;
                }
            }

            var friendlyName = SetupApiNativeMethods.ReadStringProperty(set, ref info, SetupApiNativeMethods.SpdrpFriendlyName);
            var description = SetupApiNativeMethods.ReadStringProperty(set, ref info, SetupApiNativeMethods.SpdrpDeviceDesc);
            var (status, problemNumber) = ReadNodeStatus(info.DevInst);

            nodes.Add(new SharedCameraDeviceNode(
                instanceId,
                friendlyName,
                description,
                status,
                problemNumber));
        }
    }
}

internal static class SetupApiNetworkEnumerator
{
    internal static IReadOnlyList<SharedPhysicalNetworkAdapter> EnumeratePhysicalAdapters(
        bool throwOnError = false,
        Action<string, string>? onWarning = null,
        CancellationToken cancellationToken = default)
    {
        var devices = new List<SharedPhysicalNetworkAdapter>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var classGuid = SetupApiNativeMethods.GuidDevClassNet;
        using var set = SetupApiNativeMethods.SetupDiGetClassDevs(
            ref classGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            SetupApiNativeMethods.DigcfPresent);

        if (set.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            if (throwOnError)
            {
                throw new Win32Exception(error, $"SetupDiGetClassDevsW failed for network class {classGuid}.");
            }

            onWarning?.Invoke(
                $"Network adapter enumeration failed (SetupDiGetClassDevs {error}).",
                "network.enumerate_failed");
            return devices;
        }

        for (uint index = 0; ; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var info = new SetupApiNativeMethods.SpDevinfoData
            {
                Size = (uint)Marshal.SizeOf<SetupApiNativeMethods.SpDevinfoData>(),
            };

            if (!SetupApiNativeMethods.SetupDiEnumDeviceInfo(set, index, ref info))
            {
                var error = Marshal.GetLastWin32Error();
                if (error != SetupApiNativeMethods.ErrorNoMoreItems)
                {
                    if (throwOnError)
                    {
                        throw new Win32Exception(error, $"SetupDiEnumDeviceInfo failed for network adapters at index {index}.");
                    }

                    onWarning?.Invoke(
                        $"Network adapter enumeration stopped after {index} device(s) (SetupDiEnumDeviceInfo {error}).",
                        "network.enumerate_failed");
                }

                break;
            }

            var instanceId = SetupApiNativeMethods.ReadInstanceId(set, ref info);
            if (instanceId is null || !seen.Add(instanceId))
            {
                continue;
            }

            if (!TryReadDriverMetadata(set, ref info, out var family, out var netCfgInstanceId))
            {
                continue;
            }

            var friendlyName = SetupApiNativeMethods.ReadStringProperty(set, ref info, SetupApiNativeMethods.SpdrpFriendlyName);
            var description = SetupApiNativeMethods.ReadStringProperty(set, ref info, SetupApiNativeMethods.SpdrpDeviceDesc);
            var (status, problemNumber) = SetupApiCameraEnumerator.ReadNodeStatus(info.DevInst);

            devices.Add(new SharedPhysicalNetworkAdapter(
                instanceId,
                friendlyName,
                description,
                family,
                netCfgInstanceId,
                status,
                problemNumber));
        }

        return devices;
    }

    private static bool TryReadDriverMetadata(
        SetupApiNativeMethods.SafeDeviceInfoSetHandle set,
        ref SetupApiNativeMethods.SpDevinfoData info,
        out SharedNetworkFamily family,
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
                family = SharedNetworkFamily.Wifi;
                break;
            case SetupApiNativeMethods.IfTypeEthernet:
                family = SharedNetworkFamily.Ethernet;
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
        switch (key.GetValue(valueName))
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
}
