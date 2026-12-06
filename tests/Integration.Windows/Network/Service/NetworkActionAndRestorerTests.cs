using DeviceControl.Core.Actions;
using DeviceControl.Core.Logging;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Actions.Network;
using DeviceControl.Service.Windows.State;
using Xunit;

namespace DeviceControl.Integration.Windows.Network.Service;

public sealed class NetworkActionAndRestorerTests
{
    private const string WifiId = @"PCI\VEN_8086&DEV_51F0\WIFI_0";
    private const string EthernetId = @"PCI\VEN_10EC&DEV_8168\ETH_0";

    [Theory]
    [InlineData("wifi.off", true)]
    [InlineData("wifi.on", true)]
    [InlineData("wifi.toggle", true)]
    [InlineData("ethernet.off", true)]
    [InlineData("ethernet.on", true)]
    [InlineData("ethernet.toggle", true)]
    [InlineData("camera.off", false)]
    [InlineData("mic.off", false)]
    [InlineData("bluetooth.off", false)]
    [InlineData("panic.all", false)]
    [InlineData("wifi.unknown", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Handles_accepts_only_wifi_and_ethernet_actions(string? actionId, bool expected)
    {
        Assert.Equal(expected, NetworkDeviceActionHandler.Handles(actionId));
    }

    [Fact]
    public async Task Wifi_off_records_before_disable_and_never_disables_ethernet()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(WifiId, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Enabled, isActive: true);
        controller.Add(EthernetId, "Realtek PCIe GbE", NetworkAdapterFamily.Ethernet, NetworkAdapterState.Enabled, isActive: true);

        var trace = new List<string>();
        controller.OnSetEnabled = (id, enabled) => trace.Add($"set:{id}:{enabled}");

        var recorder = new FakeDeviceChangeRecorder
        {
            OnRecord = changes => trace.Add($"record:disabled={changes.Disabled.Count}:reenabled={changes.Reenabled.Count}"),
        };
        var logger = new RecordingLogger();
        var handler = new NetworkDeviceActionHandler(controller, recorder, logger);

        var result = await handler.ExecuteAsync(Command("wifi.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("1 disabled", result.VerifiedState);
        Assert.Single(result.Items);
        Assert.Equal(WifiId, result.Items[0].ItemId);
        Assert.Equal(NetworkAdapterState.Disabled, controller.ReadState(WifiId));
        Assert.Equal(NetworkAdapterState.Enabled, controller.ReadState(EthernetId));

        Assert.Equal(["record:disabled=1:reenabled=0", $"set:{WifiId}:False"], trace);
        var entry = Assert.Single(recorder.SavedEntries);
        Assert.Equal(WifiId, entry.InstanceId);
        Assert.Equal(StateVocabulary.Wifi, entry.DeviceClass);
        Assert.True(entry.PriorEnabled);
        Assert.Equal("wifi.off", entry.ActionId);
        Assert.DoesNotContain(logger.Entries, log => log.EventName == "network.sole_connection_cut");
    }

    [Fact]
    public async Task Ethernet_off_records_before_disable_and_never_disables_wifi()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(WifiId, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Enabled, isActive: true);
        controller.Add(EthernetId, "Realtek PCIe GbE", NetworkAdapterFamily.Ethernet, NetworkAdapterState.Enabled, isActive: true);

        var recorder = new FakeDeviceChangeRecorder();
        var handler = new NetworkDeviceActionHandler(controller, recorder, new RecordingLogger());

        var result = await handler.ExecuteAsync(Command("ethernet.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("1 disabled", result.VerifiedState);
        Assert.Single(result.Items);
        Assert.Equal(EthernetId, result.Items[0].ItemId);
        Assert.Equal(NetworkAdapterState.Disabled, controller.ReadState(EthernetId));
        Assert.Equal(NetworkAdapterState.Enabled, controller.ReadState(WifiId));

        var entry = Assert.Single(recorder.SavedEntries);
        Assert.Equal(StateVocabulary.Ethernet, entry.DeviceClass);
        Assert.Equal(EthernetId, entry.InstanceId);
    }

    [Fact]
    public async Task Wifi_on_clears_record_and_reports_full_route_dns_recovery()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(WifiId, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Disabled, isActive: false);
        controller.RecoveryByInstanceId[WifiId] = new NetworkRecoveryCheck
        {
            IsLinkUp = true,
            HasDefaultGateway = true,
            HasDnsServers = true,
            Detail = "link up, default gateway and DNS ready",
        };

        var recorder = new FakeDeviceChangeRecorder();
        recorder.SavedEntries.Add(new StateDeviceEntry
        {
            InstanceId = WifiId,
            DeviceClass = StateVocabulary.Wifi,
            PriorEnabled = true,
            ActionId = "wifi.off",
        });

        var handler = new NetworkDeviceActionHandler(controller, recorder, new RecordingLogger());
        var result = await handler.ExecuteAsync(Command("wifi.on"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("1 enabled", result.VerifiedState);
        Assert.Empty(recorder.SavedEntries);
        Assert.Equal("enabled", result.Items[0].Message);
        Assert.Contains("default gateway and DNS ready", result.Items[0].Detail);
    }

    [Fact]
    public async Task Ethernet_on_honestly_reports_link_up_without_route_or_dns()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(EthernetId, "Realtek PCIe GbE", NetworkAdapterFamily.Ethernet, NetworkAdapterState.Disabled, isActive: false);
        controller.RecoveryByInstanceId[EthernetId] = new NetworkRecoveryCheck
        {
            IsLinkUp = true,
            HasDefaultGateway = false,
            HasDnsServers = false,
            Detail = "link up without default gateway or DNS",
        };

        var recorder = new FakeDeviceChangeRecorder();
        var handler = new NetworkDeviceActionHandler(controller, recorder, new RecordingLogger());

        var result = await handler.ExecuteAsync(Command("ethernet.on"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(NetworkAdapterState.Enabled, controller.ReadState(EthernetId));
        Assert.Contains("link up without full route/DNS", result.Items[0].Message);
        Assert.Contains("link up without default gateway or DNS", result.Items[0].Detail);
    }

    [Fact]
    public async Task Toggle_switches_direction_and_fails_when_all_states_unknown()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(WifiId, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Enabled, isActive: false);

        var recorder = new FakeDeviceChangeRecorder();
        var handler = new NetworkDeviceActionHandler(controller, recorder, new RecordingLogger());

        var offResult = await handler.ExecuteAsync(Command("wifi.toggle"), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, offResult.Status);
        Assert.Equal(NetworkAdapterState.Disabled, controller.ReadState(WifiId));
        Assert.Single(recorder.SavedEntries);

        var onResult = await handler.ExecuteAsync(Command("wifi.toggle"), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, onResult.Status);
        Assert.Equal(NetworkAdapterState.Enabled, controller.ReadState(WifiId));
        Assert.Empty(recorder.SavedEntries);

        controller.SetSimulatedState(WifiId, NetworkAdapterState.Unknown);
        var unknownResult = await handler.ExecuteAsync(Command("wifi.toggle"), CancellationToken.None);
        Assert.Equal(ActionStatus.Failed, unknownResult.Status);
    }

    [Fact]
    public async Task Refuses_hardware_cut_when_recording_fails()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(WifiId, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Enabled, isActive: true);

        var setCalled = false;
        controller.OnSetEnabled = (_, _) => setCalled = true;

        var recorder = new FakeDeviceChangeRecorder { RefusalMessage = "disk full" };
        var logger = new RecordingLogger();
        var handler = new NetworkDeviceActionHandler(controller, recorder, logger);

        var result = await handler.ExecuteAsync(Command("wifi.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.False(setCalled);
        Assert.Equal(NetworkAdapterState.Enabled, controller.ReadState(WifiId));
        Assert.Contains("could not be recorded", result.Items[0].Message);
        Assert.Contains("disk full", result.Detail);
        Assert.Contains(logger.Entries, log => log.EventName == "network.record_failed");
    }

    [Fact]
    public async Task Readback_decides_failure_even_when_pnputil_exits_zero()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(EthernetId, "Realtek PCIe GbE", NetworkAdapterFamily.Ethernet, NetworkAdapterState.Enabled, isActive: false);
        controller.ForceReadbackState[EthernetId] = NetworkAdapterState.Enabled;

        var recorder = new FakeDeviceChangeRecorder();
        var handler = new NetworkDeviceActionHandler(controller, recorder, new RecordingLogger());

        var result = await handler.ExecuteAsync(Command("ethernet.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal("0 disabled, 1 failed", result.VerifiedState);
        Assert.Equal(NetworkAdapterStates.Enabled, result.Items[0].VerifiedState);
        Assert.Contains("readback enabled", result.Items[0].Detail);
    }

    [Fact]
    public async Task Sole_active_connection_logs_warning_surfaces_notice_and_proceeds_with_recorded_cut()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(WifiId, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Enabled, isActive: true);
        controller.Add(EthernetId, "Realtek PCIe GbE", NetworkAdapterFamily.Ethernet, NetworkAdapterState.Enabled, isActive: false);

        var recorder = new FakeDeviceChangeRecorder();
        var logger = new RecordingLogger();
        var handler = new NetworkDeviceActionHandler(controller, recorder, logger);

        var result = await handler.ExecuteAsync(Command("wifi.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(NetworkAdapterState.Disabled, controller.ReadState(WifiId));
        Assert.Single(recorder.SavedEntries);
        Assert.Contains(
            logger.Entries,
            log => log.Level == "Warning" && log.EventName == "network.sole_connection_cut");
        Assert.Contains("sole active network connection", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sole active network connection", result.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sole active network connection", result.Items[0].Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Wifi_and_ethernet_run_concurrently_while_same_family_serializes()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(WifiId, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Enabled, isActive: true);
        controller.Add(EthernetId, "Realtek PCIe GbE", NetworkAdapterFamily.Ethernet, NetworkAdapterState.Enabled, isActive: true);

        var wifiEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ethernetEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseBoth = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        controller.CustomSetEnabledAsync = async (id, _) =>
        {
            if (id == WifiId)
            {
                wifiEntered.TrySetResult();
            }
            else if (id == EthernetId)
            {
                ethernetEntered.TrySetResult();
            }

            await releaseBoth.Task.ConfigureAwait(false);
            return new NetworkAdapterChange { Started = true, ExitCode = 0, Detail = "exit 0" };
        };

        var handler = new NetworkDeviceActionHandler(controller, new FakeDeviceChangeRecorder(), new RecordingLogger());

        var wifiTask = handler.ExecuteAsync(Command("wifi.off"), CancellationToken.None).AsTask();
        var ethTask = handler.ExecuteAsync(Command("ethernet.off"), CancellationToken.None).AsTask();

        await Task.WhenAll(wifiEntered.Task, ethernetEntered.Task)
            .WaitAsync(TimeSpan.FromSeconds(2));

        releaseBoth.SetResult();
        var results = await Task.WhenAll(wifiTask, ethTask);
        Assert.All(results, r => Assert.Equal(ActionStatus.Ok, r.Status));

        // Now verify two concurrent calls on the same family serialize.
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        controller.SetSimulatedState(WifiId, NetworkAdapterState.Enabled);
        controller.CustomSetEnabledAsync = async (id, _) =>
        {
            var seq = Interlocked.Increment(ref callCount);
            if (seq == 1)
            {
                firstEntered.TrySetResult();
                await releaseFirst.Task.ConfigureAwait(false);
            }

            return new NetworkAdapterChange { Started = true, ExitCode = 0, Detail = "exit 0" };
        };

        var firstWifi = handler.ExecuteAsync(Command("wifi.off"), CancellationToken.None).AsTask();
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var secondWifi = handler.ExecuteAsync(Command("wifi.on"), CancellationToken.None).AsTask();
        await Task.Delay(50);
        Assert.Equal(1, Volatile.Read(ref callCount));

        releaseFirst.SetResult();
        await Task.WhenAll(firstWifi, secondWifi);
        Assert.Equal(2, Volatile.Read(ref callCount));
    }

    [Fact]
    public void NetworkDeviceRestorer_validates_device_class_and_factories()
    {
        var controller = new FakeNetworkAdapterController();

        var wifi = NetworkDeviceRestorer.ForWifi(controller);
        var ethernet = NetworkDeviceRestorer.ForEthernet(controller);

        Assert.Equal(StateVocabulary.Wifi, wifi.DeviceClass);
        Assert.Equal(StateVocabulary.Ethernet, ethernet.DeviceClass);
        Assert.Throws<ArgumentException>(() => new NetworkDeviceRestorer(controller, StateVocabulary.Camera));
    }

    [Fact]
    public async Task NetworkDeviceRestorer_restores_disabled_adapter_and_reports_recovery()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(WifiId, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Disabled, isActive: false);
        controller.RecoveryByInstanceId[WifiId] = new NetworkRecoveryCheck
        {
            IsLinkUp = true,
            HasDefaultGateway = true,
            HasDnsServers = true,
            Detail = "link up, default gateway and DNS ready",
        };

        var restorer = NetworkDeviceRestorer.ForWifi(controller);
        var attempt = await restorer.RestoreAsync(
            new StateDeviceEntry
            {
                InstanceId = WifiId,
                DeviceClass = StateVocabulary.Wifi,
                PriorEnabled = true,
                ActionId = "wifi.off",
            },
            CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Restored, attempt.Kind);
        Assert.True(attempt.IsResolved);
        Assert.Contains("default gateway and DNS ready", attempt.Detail);
        Assert.Equal(NetworkAdapterState.Enabled, controller.ReadState(WifiId));
    }

    [Fact]
    public async Task NetworkDeviceRestorer_handles_already_restored_missing_and_failed_cases()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(EthernetId, "Realtek PCIe GbE", NetworkAdapterFamily.Ethernet, NetworkAdapterState.Enabled, isActive: true);

        var restorer = NetworkDeviceRestorer.ForEthernet(controller);

        // Already enabled
        var already = await restorer.RestoreAsync(
            new StateDeviceEntry
            {
                InstanceId = EthernetId,
                DeviceClass = StateVocabulary.Ethernet,
                PriorEnabled = true,
            },
            CancellationToken.None);
        Assert.Equal(RestoreAttemptKind.AlreadyRestored, already.Kind);
        Assert.True(already.IsResolved);

        // Missing device -> skipped and dropped (keepEntry: false)
        var missing = await restorer.RestoreAsync(
            new StateDeviceEntry
            {
                InstanceId = @"PCI\MISSING\0",
                DeviceClass = StateVocabulary.Ethernet,
                PriorEnabled = true,
            },
            CancellationToken.None);
        Assert.Equal(RestoreAttemptKind.Skipped, missing.Kind);
        Assert.False(missing.KeepEntry);

        // Present but unreadable -> failed and kept
        controller.SetSimulatedState(EthernetId, NetworkAdapterState.Unknown);
        var unreadable = await restorer.RestoreAsync(
            new StateDeviceEntry
            {
                InstanceId = EthernetId,
                DeviceClass = StateVocabulary.Ethernet,
                PriorEnabled = true,
            },
            CancellationToken.None);
        Assert.Equal(RestoreAttemptKind.Failed, unreadable.Kind);
        Assert.True(unreadable.KeepEntry);

        // Disabled but fails readback -> failed and kept
        controller.SetSimulatedState(EthernetId, NetworkAdapterState.Disabled);
        controller.ForceReadbackState[EthernetId] = NetworkAdapterState.Disabled;
        var failed = await restorer.RestoreAsync(
            new StateDeviceEntry
            {
                InstanceId = EthernetId,
                DeviceClass = StateVocabulary.Ethernet,
                PriorEnabled = true,
            },
            CancellationToken.None);
        Assert.Equal(RestoreAttemptKind.Failed, failed.Kind);
        Assert.True(failed.KeepEntry);

        // Mismatched class -> skipped and kept
        var mismatched = await restorer.RestoreAsync(
            new StateDeviceEntry
            {
                InstanceId = WifiId,
                DeviceClass = StateVocabulary.Wifi,
                PriorEnabled = true,
            },
            CancellationToken.None);
        Assert.Equal(RestoreAttemptKind.Skipped, mismatched.Kind);
        Assert.True(mismatched.KeepEntry);
    }

    [Fact]
    public async Task Wifi_on_when_pnputil_times_out_but_readback_confirms_enabled_succeeds_and_clears_record()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(WifiId, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Disabled, isActive: false);
        controller.CustomSetEnabledAsync = (_, _) => Task.FromResult(new NetworkAdapterChange
        {
            Started = true,
            TimedOut = true,
            ExitCode = -1,
            Detail = "pnputil did not finish within 12 seconds",
        });

        var recorder = new FakeDeviceChangeRecorder();
        recorder.SavedEntries.Add(new StateDeviceEntry
        {
            InstanceId = WifiId,
            DeviceClass = StateVocabulary.Wifi,
            PriorEnabled = true,
            ActionId = "wifi.off",
        });

        var handler = new NetworkDeviceActionHandler(controller, recorder, new RecordingLogger());
        var result = await handler.ExecuteAsync(Command("wifi.on"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("1 enabled", result.VerifiedState);
        Assert.Empty(recorder.SavedEntries);
        Assert.Contains("pnputil did not finish", result.Items[0].Detail);
    }

    [Fact]
    public async Task Wifi_on_when_pnputil_times_out_and_readback_stays_disabled_reports_timed_out()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(WifiId, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Disabled, isActive: false);
        controller.ForceReadbackState[WifiId] = NetworkAdapterState.Disabled;
        controller.CustomSetEnabledAsync = (_, _) => Task.FromResult(new NetworkAdapterChange
        {
            Started = true,
            TimedOut = true,
            ExitCode = -1,
            Detail = "pnputil did not finish within 12 seconds",
        });

        var recorder = new FakeDeviceChangeRecorder();
        recorder.SavedEntries.Add(new StateDeviceEntry
        {
            InstanceId = WifiId,
            DeviceClass = StateVocabulary.Wifi,
            PriorEnabled = true,
            ActionId = "wifi.off",
        });

        var handler = new NetworkDeviceActionHandler(controller, recorder, new RecordingLogger());
        var result = await handler.ExecuteAsync(Command("wifi.toggle"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal("0 enabled, 1 failed", result.VerifiedState);
        Assert.Contains("timed out", result.Items[0].Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("readback disabled", result.Items[0].Detail);
        Assert.Single(recorder.SavedEntries);
    }

    [Fact]
    public async Task NetworkDeviceRestorer_handles_pnputil_timeout_using_readback()
    {
        var controller = new FakeNetworkAdapterController();
        controller.Add(WifiId, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Disabled, isActive: false);
        controller.CustomSetEnabledAsync = (_, _) => Task.FromResult(new NetworkAdapterChange
        {
            Started = true,
            TimedOut = true,
            ExitCode = -1,
            Detail = "pnputil did not finish within 12 seconds",
        });

        var restorer = NetworkDeviceRestorer.ForWifi(controller);
        var entry = new StateDeviceEntry
        {
            InstanceId = WifiId,
            DeviceClass = StateVocabulary.Wifi,
            PriorEnabled = true,
            ActionId = "wifi.off",
        };

        var restored = await restorer.RestoreAsync(entry, CancellationToken.None);
        Assert.Equal(RestoreAttemptKind.Restored, restored.Kind);
        Assert.True(restored.IsResolved);

        controller.SetSimulatedState(WifiId, NetworkAdapterState.Disabled);
        controller.ForceReadbackState[WifiId] = NetworkAdapterState.Disabled;

        var timedOut = await restorer.RestoreAsync(entry, CancellationToken.None);
        Assert.Equal(RestoreAttemptKind.Failed, timedOut.Kind);
        Assert.True(timedOut.KeepEntry);
        Assert.Contains("timed out", timedOut.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("readback disabled", timedOut.Detail);
    }

    [Fact]
    public async Task Wifi_off_with_target_selector_matches_instance_id_or_netCfg_guid_and_rejects_cross_family()
    {
        var controller = new FakeNetworkAdapterController();
        var wifi2Id = @"PCI\VEN_8086&DEV_51F0\WIFI_1";
        controller.Add(WifiId, "Intel Wi-Fi 6E", NetworkAdapterFamily.Wifi, NetworkAdapterState.Enabled, isActive: true);
        controller.Add(wifi2Id, "USB Wi-Fi Dongle", NetworkAdapterFamily.Wifi, NetworkAdapterState.Enabled, isActive: false);
        controller.Add(EthernetId, "Realtek PCIe GbE", NetworkAdapterFamily.Ethernet, NetworkAdapterState.Enabled, isActive: true);

        var recorder = new FakeDeviceChangeRecorder();
        var handler = new NetworkDeviceActionHandler(controller, recorder, new RecordingLogger());

        // Target second WiFi adapter using its NetCfgInstanceId GUID (same ID format as HardwarePage).
        var wifi2Guid = controller.Enumerate().First(a => a.InstanceId == wifi2Id).NetCfgInstanceId!.Value.ToString("B");
        var result = await handler.ExecuteAsync(
            Command("wifi.off") with { TargetDevice = wifi2Guid },
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(NetworkAdapterState.Disabled, controller.ReadState(wifi2Id));
        Assert.Equal(NetworkAdapterState.Enabled, controller.ReadState(WifiId));
        Assert.Equal(NetworkAdapterState.Enabled, controller.ReadState(EthernetId));

        // Cross-family ID (Ethernet passed to wifi.off) must fail closed without disabling anything.
        var crossFamily = await handler.ExecuteAsync(
            Command("wifi.off") with { TargetDevice = EthernetId },
            CancellationToken.None);
        Assert.Equal(ActionStatus.Failed, crossFamily.Status);
        Assert.Equal(NetworkAdapterState.Enabled, controller.ReadState(EthernetId));
    }

    private static ActionCommand Command(string actionId) => new()
    {
        ActionId = actionId,
        Trigger = "test",
        Caller = @"TEST\User",
    };

    private sealed class FakeNetworkAdapterController : INetworkAdapterController
    {
        private readonly Dictionary<string, (NetworkAdapter Adapter, NetworkAdapterState State)> _adapters =
            new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, NetworkAdapterState> ForceReadbackState { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, NetworkRecoveryCheck> RecoveryByInstanceId { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        public Action<string, bool>? OnSetEnabled { get; set; }

        public Func<string, bool, Task<NetworkAdapterChange>>? CustomSetEnabledAsync { get; set; }

        public void Add(
            string instanceId,
            string description,
            NetworkAdapterFamily family,
            NetworkAdapterState state,
            bool isActive)
        {
            _adapters[instanceId] = (
                new NetworkAdapter
                {
                    InstanceId = instanceId,
                    Description = description,
                    Family = family,
                    NetCfgInstanceId = Guid.NewGuid(),
                    IsActive = isActive,
                },
                state);
        }

        public void SetSimulatedState(string instanceId, NetworkAdapterState state)
        {
            var entry = _adapters[instanceId];
            _adapters[instanceId] = (entry.Adapter, state);
        }

        public IReadOnlyList<NetworkAdapter> Enumerate() =>
            _adapters.Values.Select(entry => entry.Adapter).ToList();

        public NetworkAdapterState ReadState(string instanceId) =>
            _adapters.TryGetValue(instanceId, out var entry)
                ? entry.State
                : NetworkAdapterState.Unknown;

        public async ValueTask<NetworkAdapterChange> SetEnabledAsync(
            string instanceId,
            bool enabled,
            CancellationToken cancellationToken)
        {
            OnSetEnabled?.Invoke(instanceId, enabled);

            if (CustomSetEnabledAsync is not null)
            {
                var custom = await CustomSetEnabledAsync(instanceId, enabled).ConfigureAwait(false);
                if (custom.Started && _adapters.TryGetValue(instanceId, out var current))
                {
                    var nextState = ForceReadbackState.TryGetValue(instanceId, out var forced)
                        ? forced
                        : (enabled ? NetworkAdapterState.Enabled : NetworkAdapterState.Disabled);
                    _adapters[instanceId] = (current.Adapter with { IsActive = enabled && current.Adapter.IsActive }, nextState);
                }

                return custom;
            }

            if (_adapters.TryGetValue(instanceId, out var entry))
            {
                var nextState = ForceReadbackState.TryGetValue(instanceId, out var forced)
                    ? forced
                    : (enabled ? NetworkAdapterState.Enabled : NetworkAdapterState.Disabled);
                _adapters[instanceId] = (entry.Adapter with { IsActive = enabled && entry.Adapter.IsActive }, nextState);
            }

            return new NetworkAdapterChange
            {
                Started = true,
                ExitCode = 0,
                Detail = "exit 0",
            };
        }

        public ValueTask<NetworkAdapterState> WaitForStateAsync(
            string instanceId,
            NetworkAdapterState expected,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(ReadState(instanceId));

        public ValueTask<NetworkRecoveryCheck> WaitForRecoveryAsync(
            NetworkAdapter adapter,
            CancellationToken cancellationToken)
        {
            if (RecoveryByInstanceId.TryGetValue(adapter.InstanceId, out var check))
            {
                return ValueTask.FromResult(check);
            }

            return ValueTask.FromResult(new NetworkRecoveryCheck
            {
                IsLinkUp = true,
                HasDefaultGateway = true,
                HasDnsServers = true,
                Detail = "link up, default gateway and DNS ready",
            });
        }
    }

    private sealed class FakeDeviceChangeRecorder : IDeviceChangeRecorder
    {
        public List<StateDeviceEntry> SavedEntries { get; } = [];
        public string? RefusalMessage { get; set; }
        public Action<DeviceChangeSet>? OnRecord { get; set; }

        public ValueTask<DeviceRecordOutcome> RecordAsync(
            DeviceChangeSet changes,
            string caller,
            CancellationToken cancellationToken)
        {
            OnRecord?.Invoke(changes);

            if (RefusalMessage is not null)
            {
                return ValueTask.FromResult(DeviceRecordOutcome.Refused(RefusalMessage));
            }

            foreach (var disabled in changes.Disabled)
            {
                SavedEntries.RemoveAll(e =>
                    string.Equals(e.InstanceId, disabled.InstanceId, StringComparison.OrdinalIgnoreCase));
                SavedEntries.Add(disabled);
            }

            foreach (var reenabled in changes.Reenabled)
            {
                SavedEntries.RemoveAll(e =>
                    string.Equals(e.InstanceId, reenabled, StringComparison.OrdinalIgnoreCase));
            }

            return ValueTask.FromResult(DeviceRecordOutcome.Stored());
        }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(string Level, string Message, string? EventName)> Entries { get; } = [];

        public LogLevel MinimumLevel => LogLevel.Trace;

        public bool IsEnabled(LogLevel level) => true;

        public void Log(LogEntry entry) =>
            Entries.Add((entry.Level.ToString(), entry.Message ?? string.Empty, null));

        public void Log(LogLevel level, string message, string? eventName = null) =>
            Entries.Add((level.ToString(), message, eventName));

        public void Trace(string message, string? eventName = null) =>
            Entries.Add(("Trace", message, eventName));

        public void Debug(string message, string? eventName = null) =>
            Entries.Add(("Debug", message, eventName));

        public void Info(string message, string? eventName = null) =>
            Entries.Add(("Info", message, eventName));

        public void Warning(string message, string? eventName = null) =>
            Entries.Add(("Warning", message, eventName));

        public void Error(string message, string? eventName = null) =>
            Entries.Add(("Error", message, eventName));

        public void Flush() { }
    }
}
