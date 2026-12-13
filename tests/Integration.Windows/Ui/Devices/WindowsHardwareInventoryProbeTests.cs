using System.Net.NetworkInformation;
using DeviceControl.App.Windows.Ui.Devices;
using DeviceControl.Core.Audio;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using DeviceControl.Windows.Audio;
using DeviceControl.Windows.Bluetooth;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Devices;

public sealed class WindowsHardwareInventoryProbeTests
{
    [Fact]
    public async Task ProbeAsync_IsolatesSubsystemFailureToFailingFamilyOnly()
    {
        var expectedTimestamp = new DateTimeOffset(2026, 11, 24, 21, 0, 0, TimeSpan.Zero);
        var probe = new WindowsHardwareInventoryProbe(
            microphoneProbe: _ => throw new InvalidOperationException("COM enumerator failed"),
            cameraProbe: _ => new HardwareFamilyInventory(
                ConfigDeviceKind.Camera,
                new[] { new HardwareDeviceEntry("cam-1", "Integrated Webcam", "Enabled") }),
            bluetoothProbe: _ => Task.FromResult(new HardwareFamilyInventory(
                ConfigDeviceKind.Bluetooth,
                new[] { new HardwareDeviceEntry("bt-1", "Intel Bluetooth", "On") })),
            wifiProbe: _ => new HardwareFamilyInventory(
                ConfigDeviceKind.Wifi,
                new[] { new HardwareDeviceEntry("wifi-1", "Wi-Fi", "Up") }),
            ethernetProbe: _ => new HardwareFamilyInventory(
                ConfigDeviceKind.Ethernet,
                new[] { new HardwareDeviceEntry("eth-1", "Ethernet", "Up") }),
            utcNow: () => expectedTimestamp);

        var snapshot = await probe.ProbeAsync(CancellationToken.None);

        Assert.Equal(expectedTimestamp, snapshot.ProbedAt);
        Assert.Equal(5, snapshot.Families.Count);

        var mic = snapshot.GetFamily(ConfigDeviceKind.Microphone);
        Assert.Empty(mic.Devices);
        Assert.True(mic.HasWarning);
        Assert.Contains("COM enumerator failed", mic.Warning, StringComparison.Ordinal);

        Assert.False(snapshot.GetFamily(ConfigDeviceKind.Camera).HasWarning);
        Assert.Single(snapshot.GetFamily(ConfigDeviceKind.Camera).Devices);
        Assert.False(snapshot.GetFamily(ConfigDeviceKind.Bluetooth).HasWarning);
        Assert.False(snapshot.GetFamily(ConfigDeviceKind.Wifi).HasWarning);
        Assert.False(snapshot.GetFamily(ConfigDeviceKind.Ethernet).HasWarning);
    }

    [Fact]
    public async Task ProbeAsync_ExecutesFamilyProbesConcurrently()
    {
        using var barrier = new Barrier(2);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var micReachedBarrier = false;
        var bluetoothReachedBarrier = false;

        var probe = new WindowsHardwareInventoryProbe(
            microphoneProbe: ct =>
            {
                micReachedBarrier = barrier.SignalAndWait(TimeSpan.FromSeconds(5), ct);
                return HardwareFamilyInventory.Empty(ConfigDeviceKind.Microphone);
            },
            cameraProbe: _ => HardwareFamilyInventory.Empty(ConfigDeviceKind.Camera),
            bluetoothProbe: async ct =>
            {
                await Task.Yield();
                bluetoothReachedBarrier = barrier.SignalAndWait(TimeSpan.FromSeconds(5), ct);
                return HardwareFamilyInventory.Empty(ConfigDeviceKind.Bluetooth);
            },
            wifiProbe: _ => HardwareFamilyInventory.Empty(ConfigDeviceKind.Wifi),
            ethernetProbe: _ => HardwareFamilyInventory.Empty(ConfigDeviceKind.Ethernet));

        var snapshot = await probe.ProbeAsync(cts.Token);

        Assert.True(micReachedBarrier);
        Assert.True(bluetoothReachedBarrier);
        Assert.False(snapshot.GetFamily(ConfigDeviceKind.Microphone).HasWarning);
        Assert.False(snapshot.GetFamily(ConfigDeviceKind.Bluetooth).HasWarning);
    }

    [Fact]
    public async Task ProbeAsync_PropagatesCancellationInsteadOfSwallowingAsWarning()
    {
        using var cts = new CancellationTokenSource();
        var probe = new WindowsHardwareInventoryProbe(
            microphoneProbe: _ =>
            {
                cts.Cancel();
                return HardwareFamilyInventory.Empty(ConfigDeviceKind.Microphone);
            },
            cameraProbe: _ => HardwareFamilyInventory.Empty(ConfigDeviceKind.Camera),
            bluetoothProbe: _ => Task.FromResult(HardwareFamilyInventory.Empty(ConfigDeviceKind.Bluetooth)),
            wifiProbe: _ => HardwareFamilyInventory.Empty(ConfigDeviceKind.Wifi),
            ethernetProbe: _ => HardwareFamilyInventory.Empty(ConfigDeviceKind.Ethernet));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.ProbeAsync(cts.Token));
    }

    [Fact]
    public void BuildMicrophoneInventory_DisposesAllEndpointsAndReportsMuteAndEmptyWarnings()
    {
        var emptySource = new FakeCaptureEndpointSource(Array.Empty<FakeCaptureEndpoint>());
        var emptyResult = WindowsHardwareInventoryProbe.BuildMicrophoneInventory(emptySource);
        Assert.Empty(emptyResult.Devices);
        Assert.True(emptyResult.HasWarning);

        var ep1 = new FakeCaptureEndpoint("mic-id-1", isMuted: true, displayName: "USB Condenser Mic");
        var ep2 = new FakeCaptureEndpoint("mic-id-2", isMuted: false) { ThrowOnReadMute = true };
        var source = new FakeCaptureEndpointSource(new[] { ep1, ep2 });

        var result = WindowsHardwareInventoryProbe.BuildMicrophoneInventory(source);

        Assert.True(ep1.Disposed);
        Assert.True(ep2.Disposed);
        Assert.Equal(2, result.Devices.Count);
        Assert.True(result.HasWarning);

        var first = Assert.Single(result.Devices, d => d.Id == "mic-id-1");
        Assert.Equal("USB Condenser Mic", first.Name);
        Assert.Equal("Muted", first.StateLabel);

        var second = Assert.Single(result.Devices, d => d.Id == "mic-id-2");
        Assert.Equal("mic-id-2", second.Name);
        Assert.Equal("State unavailable", second.StateLabel);
    }

    [Fact]
    public void BuildMicrophoneInventory_PrefersDisplayNameWhenLookupNullAndFallsBackToId()
    {
        var withDisplayName = new FakeCaptureEndpoint("mic-id-1", isMuted: false, displayName: "Studio USB Mic");
        var withNullDisplayName = new FakeCaptureEndpoint("mic-id-2", isMuted: true);
        var withWhitespaceDisplayName = new FakeCaptureEndpoint("mic-id-3", isMuted: false, displayName: "   ");
        var source = new FakeCaptureEndpointSource(
            new[] { withDisplayName, withNullDisplayName, withWhitespaceDisplayName });

        var result = WindowsHardwareInventoryProbe.BuildMicrophoneInventory(source);

        Assert.Equal(3, result.Devices.Count);
        Assert.False(result.HasWarning);

        var first = Assert.Single(result.Devices, d => d.Id == "mic-id-1");
        Assert.Equal("Studio USB Mic", first.Name);

        var second = Assert.Single(result.Devices, d => d.Id == "mic-id-2");
        Assert.Equal("mic-id-2", second.Name);

        var third = Assert.Single(result.Devices, d => d.Id == "mic-id-3");
        Assert.Equal("mic-id-3", third.Name);
    }

    [Fact]
    public void BuildBluetoothInventory_FlagsMissingOffAndHardwareDisabledRadios()
    {
        var missing = WindowsHardwareInventoryProbe.BuildBluetoothInventory(Array.Empty<BluetoothRadio>());
        Assert.True(missing.HasWarning);
        Assert.Empty(missing.Devices);

        var off = WindowsHardwareInventoryProbe.BuildBluetoothInventory(new[]
        {
            new BluetoothRadio { Id = "bt0", Name = "Bluetooth", Power = BluetoothRadioPower.Off },
        });
        Assert.True(off.HasWarning);
        Assert.Equal("Off", off.Devices[0].StateLabel);
        Assert.False(off.Devices[0].IsDisabledByHardware);

        var disabled = WindowsHardwareInventoryProbe.BuildBluetoothInventory(new[]
        {
            new BluetoothRadio { Id = "bt0", Name = "Bluetooth", Power = BluetoothRadioPower.Disabled },
        });
        Assert.True(disabled.HasWarning);
        Assert.True(disabled.Devices[0].IsDisabledByHardware);

        var on = WindowsHardwareInventoryProbe.BuildBluetoothInventory(new[]
        {
            new BluetoothRadio { Id = "bt0", Name = "Bluetooth", Power = BluetoothRadioPower.On },
        });
        Assert.False(on.HasWarning);
        Assert.Equal("On", on.Devices[0].StateLabel);
    }

    [Fact]
    public void BuildCameraInventory_FlagsMissingAndHardwareDisabledDistinctFromSoftwareDisabled()
    {
        var missing = WindowsHardwareInventoryProbe.BuildCameraInventory(
            Array.Empty<(string, string?, WindowsHardwareInventoryProbe.CameraNodeStatus, uint)>());
        Assert.True(missing.HasWarning);

        var softwareDisabled = WindowsHardwareInventoryProbe.BuildCameraInventory(
            new (string, string?, WindowsHardwareInventoryProbe.CameraNodeStatus, uint)[]
            {
                ("USB\\VID_01", "Integrated Camera", WindowsHardwareInventoryProbe.CameraNodeStatus.Disabled, 22u),
            });
        Assert.False(softwareDisabled.HasWarning);
        Assert.Equal("Disabled", softwareDisabled.Devices[0].StateLabel);
        Assert.False(softwareDisabled.Devices[0].IsDisabledByHardware);

        var hardwareDisabled = WindowsHardwareInventoryProbe.BuildCameraInventory(
            new (string, string?, WindowsHardwareInventoryProbe.CameraNodeStatus, uint)[]
            {
                ("USB\\VID_02", "Privacy Switch Cam", WindowsHardwareInventoryProbe.CameraNodeStatus.HardwareDisabled, 29u),
            });
        Assert.True(hardwareDisabled.HasWarning);
        Assert.Equal("Hardware-disabled", hardwareDisabled.Devices[0].StateLabel);
        Assert.True(hardwareDisabled.Devices[0].IsDisabledByHardware);
    }

    [Fact]
    public void BuildNetworkInventory_SeparatesWifiAndPhysicalEthernetIgnoringLoopbackAndTunnel()
    {
        var adapters = new[]
        {
            new WindowsHardwareInventoryProbe.NetworkAdapterObservation(
                "lo-1", "Loopback", "Loopback Pseudo-Interface", NetworkInterfaceType.Loopback, OperationalStatus.Up),
            new WindowsHardwareInventoryProbe.NetworkAdapterObservation(
                "tun-1", "Teredo", "Teredo Tunneling", NetworkInterfaceType.Tunnel, OperationalStatus.Up),
            new WindowsHardwareInventoryProbe.NetworkAdapterObservation(
                "flt-1", "Wi-Fi-QoS Packet Scheduler-0000", "Intel Wi-Fi 6E-QoS Packet Scheduler-0000", NetworkInterfaceType.Wireless80211, OperationalStatus.Up),
            new WindowsHardwareInventoryProbe.NetworkAdapterObservation(
                "wan-1", "Local Area Connection* 6", "WAN Miniport (IP)", NetworkInterfaceType.Ethernet, OperationalStatus.Up),
            new WindowsHardwareInventoryProbe.NetworkAdapterObservation(
                "wfd-1", "Local Area Connection* 9", "Microsoft Wi-Fi Direct Virtual Adapter", NetworkInterfaceType.Wireless80211, OperationalStatus.Down),
            new WindowsHardwareInventoryProbe.NetworkAdapterObservation(
                "wifi-1", "Wi-Fi", "Intel Wi-Fi 6E", NetworkInterfaceType.Wireless80211, OperationalStatus.Down),
            new WindowsHardwareInventoryProbe.NetworkAdapterObservation(
                "eth-1", "Ethernet", "Realtek PCIe GbE", NetworkInterfaceType.GigabitEthernet, OperationalStatus.Up),
        };

        var wifi = WindowsHardwareInventoryProbe.BuildNetworkInventory(ConfigDeviceKind.Wifi, adapters);
        Assert.Single(wifi.Devices);
        Assert.Equal("wifi-1", wifi.Devices[0].Id);
        Assert.Equal("Down", wifi.Devices[0].StateLabel);
        Assert.True(wifi.HasWarning);

        var ethernet = WindowsHardwareInventoryProbe.BuildNetworkInventory(ConfigDeviceKind.Ethernet, adapters);
        Assert.Single(ethernet.Devices);
        Assert.Equal("eth-1", ethernet.Devices[0].Id);
        Assert.Equal("Up", ethernet.Devices[0].StateLabel);
        Assert.False(ethernet.HasWarning);
    }

    [Fact]
    public async Task RealProbeSmokeTest_CompletesReadOnlyAcrossAllV1FamiliesWithoutThrowing()
    {
        var probe = new WindowsHardwareInventoryProbe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var snapshot = await probe.ProbeAsync(cts.Token);

        Assert.True(snapshot.ProbedAt > DateTimeOffset.MinValue);
        foreach (var family in ActionStatusSnapshot.V1Families)
        {
            Assert.True(snapshot.Families.ContainsKey(family));
            Assert.NotNull(snapshot.Families[family].Devices);
        }
    }

    [Fact]
    public async Task RealProbeSmokeTest_MicrophoneInventoryCompletesWithoutComCastCollision()
    {
        var probe = new WindowsHardwareInventoryProbe();
        var snapshot = await probe.ProbeAsync(CancellationToken.None);

        var mic = snapshot.GetFamily(ConfigDeviceKind.Microphone);
        Assert.NotNull(mic.Devices);
        if (mic.Warning is not null)
        {
            Assert.DoesNotContain("InvalidCastException", mic.Warning, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Unable to cast COM object", mic.Warning, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void CoreAudioCaptureEndpointSource_IncludeDisplayNamesFalse_LeavesDisplayNameNull()
    {
        var source = new CoreAudioCaptureEndpointSource();

        var defaultEndpoints = source.GetActiveCaptureEndpoints();
        try
        {
            foreach (var endpoint in defaultEndpoints)
            {
                Assert.False(string.IsNullOrWhiteSpace(endpoint.Id));
                Assert.Null(endpoint.DisplayName);
            }
        }
        finally
        {
            DisposeEndpoints(defaultEndpoints);
        }

        var optOutEndpoints = source.GetActiveCaptureEndpoints(includeDisplayNames: false);
        try
        {
            foreach (var endpoint in optOutEndpoints)
            {
                Assert.False(string.IsNullOrWhiteSpace(endpoint.Id));
                Assert.Null(endpoint.DisplayName);
            }
        }
        finally
        {
            DisposeEndpoints(optOutEndpoints);
        }
    }

    [Fact]
    public void CoreAudioCaptureEndpointSource_IncludeDisplayNamesTrue_EnumeratesWithoutComCastException()
    {
        var source = new CoreAudioCaptureEndpointSource();
        var endpoints = source.GetActiveCaptureEndpoints(includeDisplayNames: true);
        try
        {
            foreach (var endpoint in endpoints)
            {
                Assert.False(string.IsNullOrWhiteSpace(endpoint.Id));
            }
        }
        finally
        {
            DisposeEndpoints(endpoints);
        }
    }

    private static void DisposeEndpoints(IReadOnlyList<ICaptureEndpoint> endpoints)
    {
        foreach (var endpoint in endpoints)
        {
            endpoint.Dispose();
        }
    }

    private sealed class FakeCaptureEndpointSource : ICaptureEndpointSource
    {
        private readonly IReadOnlyList<ICaptureEndpoint> endpoints;

        public FakeCaptureEndpointSource(IReadOnlyList<ICaptureEndpoint> endpoints) => this.endpoints = endpoints;

        public IReadOnlyList<ICaptureEndpoint> GetActiveCaptureEndpoints() => endpoints;
    }

    private sealed class FakeCaptureEndpoint : ICaptureEndpoint
    {
        private readonly bool isMuted;

        public FakeCaptureEndpoint(string id, bool isMuted, string? displayName = null)
        {
            Id = id;
            this.isMuted = isMuted;
            DisplayName = displayName;
        }

        public string Id { get; }

        public string? DisplayName { get; }

        public bool ThrowOnReadMute { get; set; }

        public bool Disposed { get; private set; }

        public bool IsMuted => ThrowOnReadMute
            ? throw new InvalidOperationException("endpoint vanished")
            : isMuted;

        public void SetMuted(bool muted) => throw new NotSupportedException("Probe must never mutate audio.");

        public void Dispose() => Disposed = true;
    }
}
