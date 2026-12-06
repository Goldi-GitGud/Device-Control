using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using DeviceControl.App.Windows.Actions.Bluetooth;
using DeviceControl.Core.Audio;
using DeviceControl.Core.Devices;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui.Devices;

[SupportedOSPlatform("windows")]
public sealed class WindowsHardwareInventoryProbe : IHardwareInventoryProbe
{
    private const int MaximumInstanceIdLength = 512;
    private const string UsbVideoService = "usbvideo";

    private readonly Func<CancellationToken, HardwareFamilyInventory> microphoneProbe;
    private readonly Func<CancellationToken, HardwareFamilyInventory> cameraProbe;
    private readonly Func<CancellationToken, Task<HardwareFamilyInventory>> bluetoothProbe;
    private readonly Func<CancellationToken, HardwareFamilyInventory> wifiProbe;
    private readonly Func<CancellationToken, HardwareFamilyInventory> ethernetProbe;
    private readonly Func<DateTimeOffset> utcNow;

    public WindowsHardwareInventoryProbe()
        : this(
            ProbeMicrophoneCore,
            ProbeCameraCore,
            ProbeBluetoothCoreAsync,
            ProbeWifiCore,
            ProbeEthernetCore,
            static () => DateTimeOffset.UtcNow)
    {
    }

    internal WindowsHardwareInventoryProbe(
        Func<CancellationToken, HardwareFamilyInventory> microphoneProbe,
        Func<CancellationToken, HardwareFamilyInventory> cameraProbe,
        Func<CancellationToken, Task<HardwareFamilyInventory>> bluetoothProbe,
        Func<CancellationToken, HardwareFamilyInventory> wifiProbe,
        Func<CancellationToken, HardwareFamilyInventory> ethernetProbe,
        Func<DateTimeOffset>? utcNow = null)
    {
        this.microphoneProbe = microphoneProbe ?? throw new ArgumentNullException(nameof(microphoneProbe));
        this.cameraProbe = cameraProbe ?? throw new ArgumentNullException(nameof(cameraProbe));
        this.bluetoothProbe = bluetoothProbe ?? throw new ArgumentNullException(nameof(bluetoothProbe));
        this.wifiProbe = wifiProbe ?? throw new ArgumentNullException(nameof(wifiProbe));
        this.ethernetProbe = ethernetProbe ?? throw new ArgumentNullException(nameof(ethernetProbe));
        this.utcNow = utcNow ?? (static () => DateTimeOffset.UtcNow);
    }

    public async Task<HardwareInventorySnapshot> ProbeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var microphoneTask = Task.Run(
            () => RunIsolated(ConfigDeviceKind.Microphone, microphoneProbe, cancellationToken),
            cancellationToken);
        var cameraTask = Task.Run(
            () => RunIsolated(ConfigDeviceKind.Camera, cameraProbe, cancellationToken),
            cancellationToken);
        var bluetoothTask = Task.Run(
            () => RunIsolatedAsync(ConfigDeviceKind.Bluetooth, bluetoothProbe, cancellationToken),
            cancellationToken);
        var wifiTask = Task.Run(
            () => RunIsolated(ConfigDeviceKind.Wifi, wifiProbe, cancellationToken),
            cancellationToken);
        var ethernetTask = Task.Run(
            () => RunIsolated(ConfigDeviceKind.Ethernet, ethernetProbe, cancellationToken),
            cancellationToken);

        await Task.WhenAll(
                microphoneTask,
                cameraTask,
                bluetoothTask,
                wifiTask,
                ethernetTask)
            .ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        var families = new Dictionary<ConfigDeviceKind, HardwareFamilyInventory>(
            ActionStatusSnapshot.V1Families.Count)
        {
            [ConfigDeviceKind.Microphone] = await microphoneTask.ConfigureAwait(false),
            [ConfigDeviceKind.Camera] = await cameraTask.ConfigureAwait(false),
            [ConfigDeviceKind.Bluetooth] = await bluetoothTask.ConfigureAwait(false),
            [ConfigDeviceKind.Wifi] = await wifiTask.ConfigureAwait(false),
            [ConfigDeviceKind.Ethernet] = await ethernetTask.ConfigureAwait(false),
        };

        return new HardwareInventorySnapshot(
            new ReadOnlyDictionary<ConfigDeviceKind, HardwareFamilyInventory>(families),
            utcNow());
    }

    internal static HardwareFamilyInventory BuildMicrophoneInventory(ICaptureEndpointSource endpointSource)
    {
        ArgumentNullException.ThrowIfNull(endpointSource);

        var endpoints = endpointSource.GetActiveCaptureEndpoints();
        try
        {
            if (endpoints.Count == 0)
            {
                return HardwareFamilyInventory.Empty(
                    ConfigDeviceKind.Microphone,
                    "No active microphone capture endpoints detected.");
            }

            var entries = new List<HardwareDeviceEntry>(endpoints.Count);
            var readFailures = 0;

            foreach (var endpoint in endpoints)
            {
                var name = !string.IsNullOrWhiteSpace(endpoint.DisplayName)
                    ? endpoint.DisplayName
                    : endpoint.Id;

                string stateLabel;
                try
                {
                    stateLabel = endpoint.IsMuted ? "Muted" : "Unmuted";
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    readFailures++;
                    stateLabel = "State unavailable";
                    entries.Add(new HardwareDeviceEntry(
                        endpoint.Id,
                        name,
                        stateLabel,
                        Detail: ex.Message));
                    continue;
                }

                entries.Add(new HardwareDeviceEntry(
                    endpoint.Id,
                    name,
                    stateLabel));
            }

            entries.Sort(static (left, right) =>
                string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));

            var warning = readFailures > 0
                ? $"Could not read mute state for {readFailures} microphone endpoint(s)."
                : null;

            return new HardwareFamilyInventory(ConfigDeviceKind.Microphone, entries, warning);
        }
        finally
        {
            foreach (var endpoint in endpoints)
            {
                try
                {
                    endpoint.Dispose();
                }
                catch (Exception)
                {
                    // Best-effort cleanup of remaining COM handles.
                }
            }
        }
    }

    internal static HardwareFamilyInventory BuildBluetoothInventory(IReadOnlyList<BluetoothRadio> radios)
    {
        ArgumentNullException.ThrowIfNull(radios);

        if (radios.Count == 0)
        {
            return HardwareFamilyInventory.Empty(
                ConfigDeviceKind.Bluetooth,
                "No Bluetooth radio detected.");
        }

        var entries = new List<HardwareDeviceEntry>(radios.Count);
        var hasDisabled = false;
        var hasOff = false;
        var hasUnknown = false;
        var hasOn = false;

        foreach (var radio in radios)
        {
            var isHardwareDisabled = radio.Power == BluetoothRadioPower.Disabled;
            switch (radio.Power)
            {
                case BluetoothRadioPower.On:
                    hasOn = true;
                    break;
                case BluetoothRadioPower.Off:
                    hasOff = true;
                    break;
                case BluetoothRadioPower.Disabled:
                    hasDisabled = true;
                    break;
                default:
                    hasUnknown = true;
                    break;
            }

            var displayName = string.IsNullOrWhiteSpace(radio.Name) ? radio.Id : radio.Name;
            entries.Add(new HardwareDeviceEntry(
                radio.Id,
                displayName,
                DescribeBluetoothPower(radio.Power),
                IsDisabledByHardware: isHardwareDisabled));
        }

        entries.Sort(static (left, right) =>
            string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));

        string? warning = null;
        if (hasDisabled)
        {
            warning = "Bluetooth radio is disabled by hardware or policy.";
        }
        else if (!hasOn && hasOff)
        {
            warning = "Bluetooth radio is turned off.";
        }
        else if (hasOff)
        {
            warning = "One or more Bluetooth radios are turned off.";
        }
        else if (hasUnknown)
        {
            warning = "Bluetooth radio power state could not be determined.";
        }

        return new HardwareFamilyInventory(ConfigDeviceKind.Bluetooth, entries, warning);
    }

    internal static HardwareFamilyInventory BuildCameraInventory(
        IReadOnlyList<(string InstanceId, string? DisplayName, CameraNodeStatus Status, uint ProblemNumber)> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        if (nodes.Count == 0)
        {
            return HardwareFamilyInventory.Empty(
                ConfigDeviceKind.Camera,
                "No camera devices detected.");
        }

        var entries = new List<HardwareDeviceEntry>(nodes.Count);
        var hasHardwareDisabled = false;

        foreach (var (instanceId, displayName, status, problemNumber) in nodes)
        {
            var name = string.IsNullOrWhiteSpace(displayName) ? instanceId : displayName;
            var isHardwareDisabled = status == CameraNodeStatus.HardwareDisabled;
            if (isHardwareDisabled)
            {
                hasHardwareDisabled = true;
            }

            var stateLabel = status switch
            {
                CameraNodeStatus.Enabled => "Enabled",
                CameraNodeStatus.Disabled => "Disabled",
                CameraNodeStatus.HardwareDisabled => "Hardware-disabled",
                CameraNodeStatus.Problem => $"Problem ({problemNumber})",
                _ => "Present (not started)",
            };

            entries.Add(new HardwareDeviceEntry(
                instanceId,
                name,
                stateLabel,
                IsDisabledByHardware: isHardwareDisabled));
        }

        entries.Sort(static (left, right) =>
            string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));

        var warning = hasHardwareDisabled
            ? "One or more camera devices are disabled by hardware."
            : null;

        return new HardwareFamilyInventory(ConfigDeviceKind.Camera, entries, warning);
    }

    internal static HardwareFamilyInventory BuildNetworkInventory(
        ConfigDeviceKind family,
        IEnumerable<NetworkAdapterObservation> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);

        if (family is not (ConfigDeviceKind.Wifi or ConfigDeviceKind.Ethernet))
        {
            throw new ArgumentOutOfRangeException(nameof(family), family, "Expected WiFi or Ethernet family.");
        }

        var entries = new List<HardwareDeviceEntry>();
        var anyUp = false;

        foreach (var adapter in adapters)
        {
            if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            var matchesFamily = family == ConfigDeviceKind.Wifi
                ? adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                : IsPhysicalEthernetType(adapter.NetworkInterfaceType);

            if (!matchesFamily)
            {
                continue;
            }

            if (adapter.OperationalStatus == OperationalStatus.Up)
            {
                anyUp = true;
            }

            var displayName = FormatNetworkDisplayName(adapter.Name, adapter.Description, adapter.Id);
            entries.Add(new HardwareDeviceEntry(
                adapter.Id,
                displayName,
                FormatOperationalStatus(adapter.OperationalStatus),
                Detail: adapter.Description));
        }

        entries.Sort(static (left, right) =>
            string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));

        var familyLabel = family == ConfigDeviceKind.Wifi ? "WiFi" : "Ethernet";
        string? warning = null;
        if (entries.Count == 0)
        {
            warning = $"No {familyLabel} adapters detected.";
        }
        else if (!anyUp)
        {
            warning = $"All {familyLabel} adapters are down or disabled.";
        }

        return new HardwareFamilyInventory(family, entries, warning);
    }

    internal static bool IsPhysicalEthernetType(NetworkInterfaceType type) =>
        type is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx
            or NetworkInterfaceType.Ethernet3Megabit;

    internal enum CameraNodeStatus
    {
        Unknown = 0,
        Enabled = 1,
        Disabled = 2,
        HardwareDisabled = 3,
        Problem = 4,
    }

    internal sealed record NetworkAdapterObservation(
        string Id,
        string Name,
        string Description,
        NetworkInterfaceType NetworkInterfaceType,
        OperationalStatus OperationalStatus);

    private static HardwareFamilyInventory RunIsolated(
        ConfigDeviceKind family,
        Func<CancellationToken, HardwareFamilyInventory> probe,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            return probe(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return HardwareFamilyInventory.Empty(
                family,
                $"Probe failed for {FormatFamilyLabel(family)}: {ex.Message}");
        }
    }

    private static async Task<HardwareFamilyInventory> RunIsolatedAsync(
        ConfigDeviceKind family,
        Func<CancellationToken, Task<HardwareFamilyInventory>> probe,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            return await probe(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return HardwareFamilyInventory.Empty(
                family,
                $"Probe failed for {FormatFamilyLabel(family)}: {ex.Message}");
        }
    }

    private static HardwareFamilyInventory ProbeMicrophoneCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return BuildMicrophoneInventory(
            new CaptureEndpointSourceWithDisplayNames(new CoreAudioCaptureEndpointSource()));
    }

    private sealed class CaptureEndpointSourceWithDisplayNames : ICaptureEndpointSource
    {
        private readonly CoreAudioCaptureEndpointSource inner;

        internal CaptureEndpointSourceWithDisplayNames(CoreAudioCaptureEndpointSource inner) =>
            this.inner = inner;

        public IReadOnlyList<ICaptureEndpoint> GetActiveCaptureEndpoints() =>
            inner.GetActiveCaptureEndpoints(includeDisplayNames: true);
    }

    private static async Task<HardwareFamilyInventory> ProbeBluetoothCoreAsync(CancellationToken cancellationToken)
    {
        var controller = new WindowsBluetoothRadioController();
        var radios = await controller.EnumerateAsync(cancellationToken).ConfigureAwait(false);
        return BuildBluetoothInventory(radios);
    }

    private enum CameraScanMode
    {
        AllCameraClass = 0,
        UsbVideoOrVirtual = 1,
        VirtualOnly = 2,
    }

    private static HardwareFamilyInventory ProbeCameraCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var nodes = new List<(string InstanceId, string? DisplayName, CameraNodeStatus Status, uint ProblemNumber)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        EnumerateCameraClass(HardwareNativeMethods.GuidDevClassCamera, CameraScanMode.AllCameraClass, seen, nodes, cancellationToken);
        EnumerateCameraClass(HardwareNativeMethods.GuidDevClassImage, CameraScanMode.UsbVideoOrVirtual, seen, nodes, cancellationToken);
        EnumerateCameraClass(HardwareNativeMethods.GuidDevClassMedia, CameraScanMode.VirtualOnly, seen, nodes, cancellationToken);

        return BuildCameraInventory(nodes);
    }

    private static HardwareFamilyInventory ProbeWifiCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return BuildNetworkInventory(ConfigDeviceKind.Wifi, ReadAllNetworkAdapters());
    }

    private static HardwareFamilyInventory ProbeEthernetCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return BuildNetworkInventory(ConfigDeviceKind.Ethernet, ReadAllNetworkAdapters());
    }

    private static IEnumerable<NetworkAdapterObservation> ReadAllNetworkAdapters()
    {
        var interfaces = NetworkInterface.GetAllNetworkInterfaces();
        var results = new List<NetworkAdapterObservation>(interfaces.Length);
        foreach (var nic in interfaces)
        {
            results.Add(new NetworkAdapterObservation(
                nic.Id,
                nic.Name,
                nic.Description,
                nic.NetworkInterfaceType,
                nic.OperationalStatus));
        }

        return results;
    }

    private static void EnumerateCameraClass(
        Guid classGuid,
        CameraScanMode mode,
        HashSet<string> seen,
        List<(string InstanceId, string? DisplayName, CameraNodeStatus Status, uint ProblemNumber)> nodes,
        CancellationToken cancellationToken)
    {
        using var set = HardwareNativeMethods.SetupDiGetClassDevs(
            ref classGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            HardwareNativeMethods.DigcfPresent);

        if (set.IsInvalid)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                $"SetupDiGetClassDevsW failed for class {classGuid}.");
        }

        for (uint index = 0; ; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var info = new HardwareNativeMethods.SpDevinfoData
            {
                Size = (uint)Marshal.SizeOf<HardwareNativeMethods.SpDevinfoData>(),
            };

            if (!HardwareNativeMethods.SetupDiEnumDeviceInfo(set, index, ref info))
            {
                var error = Marshal.GetLastWin32Error();
                if (error == HardwareNativeMethods.ErrorNoMoreItems)
                {
                    break;
                }

                throw new Win32Exception(
                    error,
                    $"SetupDiEnumDeviceInfo failed for class {classGuid} at index {index}.");
            }

            var instanceId = ReadInstanceId(set, ref info);
            if (instanceId is null || !seen.Add(instanceId))
            {
                continue;
            }

            var serviceName = ReadStringProperty(set, ref info, HardwareNativeMethods.SpdrpService);
            var friendlyName = ReadStringProperty(set, ref info, HardwareNativeMethods.SpdrpFriendlyName);
            var description = ReadStringProperty(set, ref info, HardwareNativeMethods.SpdrpDeviceDesc);
            var displayName = friendlyName ?? description;

            bool isVirtual;
            switch (mode)
            {
                case CameraScanMode.AllCameraClass:
                    isVirtual = VirtualCameraMatcher.IsVirtualCamera(
                        instanceId,
                        serviceName,
                        displayName,
                        isCameraClass: true);
                    break;

                case CameraScanMode.UsbVideoOrVirtual:
                    isVirtual = VirtualCameraMatcher.IsVirtualCameraInAuxiliaryClass(
                        instanceId,
                        serviceName,
                        displayName);
                    if (!isVirtual
                        && !string.Equals(serviceName, UsbVideoService, StringComparison.OrdinalIgnoreCase))
                    {
                        seen.Remove(instanceId);
                        continue;
                    }

                    break;

                case CameraScanMode.VirtualOnly:
                    if (!VirtualCameraMatcher.IsVirtualCameraInAuxiliaryClass(
                        instanceId,
                        serviceName,
                        displayName))
                    {
                        seen.Remove(instanceId);
                        continue;
                    }

                    isVirtual = true;
                    break;

                default:
                    isVirtual = false;
                    break;
            }

            if (isVirtual
                && !string.IsNullOrWhiteSpace(displayName)
                && !displayName.Contains("virtual", StringComparison.OrdinalIgnoreCase))
            {
                displayName += " (Virtual)";
            }

            var (status, problemNumber) = ReadCameraNodeStatus(info.DevInst);
            nodes.Add((instanceId, displayName, status, problemNumber));
        }
    }

    private static (CameraNodeStatus Status, uint ProblemNumber) ReadCameraNodeStatus(uint devInst)
    {
        if (devInst == 0)
        {
            return (CameraNodeStatus.Unknown, 0);
        }

        var result = HardwareNativeMethods.CmGetDevNodeStatus(
            out var nodeStatus,
            out var problemNumber,
            devInst,
            0);

        if (result != HardwareNativeMethods.CrSuccess)
        {
            return (CameraNodeStatus.Unknown, 0);
        }

        if ((nodeStatus & HardwareNativeMethods.DnHasProblem) != 0)
        {
            return problemNumber switch
            {
                HardwareNativeMethods.CmProbHardwareDisabled => (CameraNodeStatus.HardwareDisabled, problemNumber),
                HardwareNativeMethods.CmProbDisabled => (CameraNodeStatus.Disabled, problemNumber),
                _ => (CameraNodeStatus.Problem, problemNumber),
            };
        }

        return (nodeStatus & HardwareNativeMethods.DnStarted) != 0
            ? (CameraNodeStatus.Enabled, 0u)
            : (CameraNodeStatus.Unknown, 0u);
    }

    private static string? ReadInstanceId(
        HardwareNativeMethods.SafeDeviceInfoSetHandle set,
        ref HardwareNativeMethods.SpDevinfoData info)
    {
        var buffer = new StringBuilder(MaximumInstanceIdLength);
        if (!HardwareNativeMethods.SetupDiGetDeviceInstanceId(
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
        HardwareNativeMethods.SafeDeviceInfoSetHandle set,
        ref HardwareNativeMethods.SpDevinfoData info,
        uint property)
    {
        var probed = HardwareNativeMethods.SetupDiGetDeviceRegistryProperty(
            set,
            ref info,
            property,
            out _,
            null,
            0,
            out var requiredSize);

        if ((!probed && Marshal.GetLastWin32Error() != HardwareNativeMethods.ErrorInsufficientBuffer)
            || requiredSize == 0)
        {
            return null;
        }

        var buffer = new byte[requiredSize];
        if (!HardwareNativeMethods.SetupDiGetDeviceRegistryProperty(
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
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string DescribeBluetoothPower(BluetoothRadioPower power) =>
        power switch
        {
            BluetoothRadioPower.On => "On",
            BluetoothRadioPower.Off => "Off",
            BluetoothRadioPower.Disabled => "Disabled (hardware/policy)",
            _ => "Unknown",
        };

    private static string FormatNetworkDisplayName(string name, string description, string id)
    {
        var hasName = !string.IsNullOrWhiteSpace(name);
        var hasDescription = !string.IsNullOrWhiteSpace(description);

        if (hasName && hasDescription && !string.Equals(name, description, StringComparison.OrdinalIgnoreCase))
        {
            return $"{name} ({description})";
        }

        if (hasName)
        {
            return name;
        }

        return hasDescription ? description : id;
    }

    private static string FormatOperationalStatus(OperationalStatus status) =>
        status switch
        {
            OperationalStatus.Up => "Up",
            OperationalStatus.Down => "Down",
            OperationalStatus.Dormant => "Dormant",
            OperationalStatus.NotPresent => "Not present",
            OperationalStatus.LowerLayerDown => "Lower layer down",
            OperationalStatus.Testing => "Testing",
            _ => "Unknown",
        };

    private static string FormatFamilyLabel(ConfigDeviceKind family) =>
        family switch
        {
            ConfigDeviceKind.Microphone => "Microphone",
            ConfigDeviceKind.Camera => "Camera",
            ConfigDeviceKind.Bluetooth => "Bluetooth",
            ConfigDeviceKind.Wifi => "WiFi",
            ConfigDeviceKind.Ethernet => "Ethernet",
            _ => family.ToString(),
        };
}
