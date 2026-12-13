using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using DeviceControl.Core.Audio;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using DeviceControl.Windows.Audio;
using DeviceControl.Windows.Bluetooth;
using DeviceControl.Windows.Devices;

namespace DeviceControl.App.Windows.Ui.Devices;

[SupportedOSPlatform("windows")]
public sealed class WindowsHardwareInventoryProbe : IHardwareInventoryProbe
{
    private readonly Func<CancellationToken, HardwareFamilyInventory> microphoneProbe;
    private readonly Func<CancellationToken, HardwareFamilyInventory> cameraProbe;
    private readonly Func<CancellationToken, Task<HardwareFamilyInventory>> bluetoothProbe;
    private readonly Func<CancellationToken, HardwareFamilyInventory> wifiProbe;
    private readonly Func<CancellationToken, HardwareFamilyInventory> ethernetProbe;
    private readonly Func<DateTimeOffset> utcNow;
    private readonly bool useSharedPhysicalNetworkProbe;

    public WindowsHardwareInventoryProbe()
        : this(
            ProbeMicrophoneCore,
            ProbeCameraCore,
            ProbeBluetoothCoreAsync,
            ProbeWifiCore,
            ProbeEthernetCore,
            static () => DateTimeOffset.UtcNow,
            useSharedPhysicalNetworkProbe: true)
    {
    }

    internal WindowsHardwareInventoryProbe(
        Func<CancellationToken, HardwareFamilyInventory> microphoneProbe,
        Func<CancellationToken, HardwareFamilyInventory> cameraProbe,
        Func<CancellationToken, Task<HardwareFamilyInventory>> bluetoothProbe,
        Func<CancellationToken, HardwareFamilyInventory> wifiProbe,
        Func<CancellationToken, HardwareFamilyInventory> ethernetProbe,
        Func<DateTimeOffset>? utcNow = null)
        : this(
            microphoneProbe,
            cameraProbe,
            bluetoothProbe,
            wifiProbe,
            ethernetProbe,
            utcNow,
            useSharedPhysicalNetworkProbe: false)
    {
    }

    private WindowsHardwareInventoryProbe(
        Func<CancellationToken, HardwareFamilyInventory> microphoneProbe,
        Func<CancellationToken, HardwareFamilyInventory> cameraProbe,
        Func<CancellationToken, Task<HardwareFamilyInventory>> bluetoothProbe,
        Func<CancellationToken, HardwareFamilyInventory> wifiProbe,
        Func<CancellationToken, HardwareFamilyInventory> ethernetProbe,
        Func<DateTimeOffset>? utcNow,
        bool useSharedPhysicalNetworkProbe)
    {
        this.microphoneProbe = microphoneProbe ?? throw new ArgumentNullException(nameof(microphoneProbe));
        this.cameraProbe = cameraProbe ?? throw new ArgumentNullException(nameof(cameraProbe));
        this.bluetoothProbe = bluetoothProbe ?? throw new ArgumentNullException(nameof(bluetoothProbe));
        this.wifiProbe = wifiProbe ?? throw new ArgumentNullException(nameof(wifiProbe));
        this.ethernetProbe = ethernetProbe ?? throw new ArgumentNullException(nameof(ethernetProbe));
        this.utcNow = utcNow ?? (static () => DateTimeOffset.UtcNow);
        this.useSharedPhysicalNetworkProbe = useSharedPhysicalNetworkProbe;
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

        HardwareFamilyInventory wifiInventory;
        HardwareFamilyInventory ethernetInventory;
        if (useSharedPhysicalNetworkProbe)
        {
            var networkTask = Task.Run(
                () => ProbePhysicalNetworksSafe(cancellationToken),
                cancellationToken);

            await Task.WhenAll(microphoneTask, cameraTask, bluetoothTask, networkTask)
                .ConfigureAwait(false);

            (wifiInventory, ethernetInventory) = await networkTask.ConfigureAwait(false);
        }
        else
        {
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

            wifiInventory = await wifiTask.ConfigureAwait(false);
            ethernetInventory = await ethernetTask.ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var families = new Dictionary<ConfigDeviceKind, HardwareFamilyInventory>(
            ActionStatusSnapshot.V1Families.Count)
        {
            [ConfigDeviceKind.Microphone] = await microphoneTask.ConfigureAwait(false),
            [ConfigDeviceKind.Camera] = await cameraTask.ConfigureAwait(false),
            [ConfigDeviceKind.Bluetooth] = await bluetoothTask.ConfigureAwait(false),
            [ConfigDeviceKind.Wifi] = wifiInventory,
            [ConfigDeviceKind.Ethernet] = ethernetInventory,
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
            if (IsIgnoredNetworkAdapter(adapter))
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

    private static HardwareFamilyInventory ProbeCameraCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var enumerated = SetupApiCameraEnumerator.Enumerate(
            throwOnError: true,
            cancellationToken: cancellationToken);

        var nodes = new List<(string InstanceId, string? DisplayName, CameraNodeStatus Status, uint ProblemNumber)>(enumerated.Count);
        foreach (var node in enumerated)
        {
            nodes.Add((
                node.InstanceId,
                node.FriendlyName ?? node.Description,
                (CameraNodeStatus)node.Status,
                node.ProblemNumber));
        }

        return BuildCameraInventory(nodes);
    }

    private static HardwareFamilyInventory ProbeWifiCore(CancellationToken cancellationToken) =>
        ProbePhysicalNetworks(cancellationToken).Wifi;

    private static HardwareFamilyInventory ProbeEthernetCore(CancellationToken cancellationToken) =>
        ProbePhysicalNetworks(cancellationToken).Ethernet;

    private static (HardwareFamilyInventory Wifi, HardwareFamilyInventory Ethernet) ProbePhysicalNetworksSafe(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            return ProbePhysicalNetworks(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (
                HardwareFamilyInventory.Empty(ConfigDeviceKind.Wifi, $"Probe failed for WiFi: {ex.Message}"),
                HardwareFamilyInventory.Empty(ConfigDeviceKind.Ethernet, $"Probe failed for Ethernet: {ex.Message}"));
        }
    }

    private static (HardwareFamilyInventory Wifi, HardwareFamilyInventory Ethernet) ProbePhysicalNetworks(
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var physical = SetupApiNetworkEnumerator.EnumeratePhysicalAdapters(
            throwOnError: true,
            cancellationToken: cancellationToken);

        Dictionary<Guid, NetworkInterface>? interfacesByGuid = null;
        try
        {
            var all = NetworkInterface.GetAllNetworkInterfaces();
            interfacesByGuid = new Dictionary<Guid, NetworkInterface>(all.Length);
            foreach (var nic in all)
            {
                if (Guid.TryParse(nic.Id, out var guid))
                {
                    interfacesByGuid[guid] = nic;
                }
            }
        }
        catch (NetworkInformationException)
        {
            interfacesByGuid = null;
        }

        var wifiEntries = new List<HardwareDeviceEntry>();
        var ethEntries = new List<HardwareDeviceEntry>();
        var wifiUp = false;
        var ethUp = false;

        foreach (var adapter in physical)
        {
            cancellationToken.ThrowIfCancellationRequested();

            NetworkInterface? nic = null;
            if (interfacesByGuid is not null && adapter.NetCfgInstanceId is Guid cfgGuid)
            {
                interfacesByGuid.TryGetValue(cfgGuid, out nic);
            }

            var isWifi = adapter.Family == SharedNetworkFamily.Wifi;
            var rawDescription = adapter.FriendlyName ?? adapter.Description ?? nic?.Description ?? string.Empty;
            var displayName = FormatNetworkDisplayName(nic?.Name ?? string.Empty, rawDescription, adapter.InstanceId);

            string stateLabel;
            var isDisabledByHardware = adapter.Status == SharedCameraNodeStatus.HardwareDisabled;
            if (nic is not null && adapter.Status == SharedCameraNodeStatus.Enabled)
            {
                stateLabel = FormatOperationalStatus(nic.OperationalStatus);
                if (nic.OperationalStatus == OperationalStatus.Up)
                {
                    if (isWifi)
                    {
                        wifiUp = true;
                    }
                    else
                    {
                        ethUp = true;
                    }
                }
            }
            else
            {
                stateLabel = adapter.Status switch
                {
                    SharedCameraNodeStatus.Enabled => "Enabled",
                    SharedCameraNodeStatus.Disabled => "Disabled",
                    SharedCameraNodeStatus.HardwareDisabled => "Hardware-disabled",
                    SharedCameraNodeStatus.Problem => $"Problem ({adapter.ProblemNumber})",
                    _ => nic is not null ? FormatOperationalStatus(nic.OperationalStatus) : "Not present",
                };
            }

            var entry = new HardwareDeviceEntry(
                adapter.InstanceId,
                displayName,
                stateLabel,
                Detail: string.IsNullOrWhiteSpace(rawDescription) ? null : rawDescription,
                IsDisabledByHardware: isDisabledByHardware);

            if (isWifi)
            {
                wifiEntries.Add(entry);
            }
            else
            {
                ethEntries.Add(entry);
            }
        }

        return (
            FinalizeNetworkInventory(ConfigDeviceKind.Wifi, wifiEntries, wifiUp),
            FinalizeNetworkInventory(ConfigDeviceKind.Ethernet, ethEntries, ethUp));
    }

    private static HardwareFamilyInventory FinalizeNetworkInventory(
        ConfigDeviceKind family,
        List<HardwareDeviceEntry> entries,
        bool anyUp)
    {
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

    private static bool IsIgnoredNetworkAdapter(NetworkAdapterObservation adapter)
    {
        if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback
            or NetworkInterfaceType.Tunnel
            or NetworkInterfaceType.Ppp
            or NetworkInterfaceType.Slip)
        {
            return true;
        }

        return ContainsIgnoredAdapterToken(adapter.Name)
            || ContainsIgnoredAdapterToken(adapter.Description);
    }

    private static bool ContainsIgnoredAdapterToken(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return text.Contains("QoS Packet Scheduler", StringComparison.OrdinalIgnoreCase)
            || text.Contains("LightWeight Filter", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Native WiFi Filter Driver", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Virtual WiFi Filter Driver", StringComparison.OrdinalIgnoreCase)
            || text.Contains("WFP Native MAC Layer", StringComparison.OrdinalIgnoreCase)
            || text.Contains("WFP 802.3 MAC Layer", StringComparison.OrdinalIgnoreCase)
            || text.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Kernel Debug Network Adapter", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Wi-Fi Direct Virtual Adapter", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Personal Area Network", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Virtual Switch Extension", StringComparison.OrdinalIgnoreCase);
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
