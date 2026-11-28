using DeviceControl.Core.Actions;
using DeviceControl.Integration.Windows.Camera;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Integration.Windows.State;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Actions.Camera;
using DeviceControl.Service.Windows.Actions.Network;
using DeviceControl.Service.Windows.Hosting;
using DeviceControl.Service.Windows.Logging;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Service.Windows.State;
using Xunit;
using RecordingLogger = DeviceControl.Integration.Windows.Ipc.RecordingLogger;
using StateRecordingLogger = DeviceControl.Integration.Windows.State.RecordingLogger;

namespace DeviceControl.Integration.Windows.Actions;

public sealed class DeviceActionExecutorWiringTests
{
    private const string CameraA = @"USB\VID_0001&PID_0001\CAM_A";
    private const string WifiA = @"PCI\VEN_8086&DEV_51F0\WIFI_A";
    private const string EthernetA = @"PCI\VEN_10EC&DEV_8168\ETH_A";

    private static (DeviceActionExecutor Executor,
        FakeCameraDeviceController Camera,
        FakeNetworkAdapterController Network,
        RecordingDeviceRecorder Recorder,
        RecordingLogger Logger) Create()
    {
        var camera = new FakeCameraDeviceController();
        var network = new FakeNetworkAdapterController();
        var recorder = new RecordingDeviceRecorder();
        var logger = new RecordingLogger();

        var executor = new DeviceActionExecutor(
            new CameraDeviceActionHandler(camera, recorder, logger),
            new NetworkDeviceActionHandler(network, recorder, logger),
            logger);

        return (executor, camera, network, recorder, logger);
    }

    private static ActionCommand Command(string actionId) =>
        new()
        {
            ActionId = actionId,
            Trigger = "hotkey",
            Caller = "test-caller",
        };

    [Theory]
    [InlineData("camera.off")]
    [InlineData("camera.on")]
    [InlineData("camera.toggle")]
    [InlineData("wifi.off")]
    [InlineData("wifi.on")]
    [InlineData("wifi.toggle")]
    [InlineData("ethernet.off")]
    [InlineData("ethernet.on")]
    [InlineData("ethernet.toggle")]
    public void CanExecute_WithNetworkHandler_OwnsCameraWifiAndEthernet(string actionId)
    {
        var (executor, _, _, _, _) = Create();

        Assert.True(executor.CanExecute(actionId));
    }

    [Theory]
    [InlineData("mic.off")]
    [InlineData("mic.on")]
    [InlineData("bluetooth.off")]
    [InlineData("bluetooth.on")]
    [InlineData("panic.all")]
    [InlineData("launch.app")]
    public void CanExecute_WithNetworkHandler_RejectsUnownedFamilies(string actionId)
    {
        var (executor, _, _, _, _) = Create();

        Assert.False(executor.CanExecute(actionId));
    }

    [Fact]
    public async Task ExecuteAsync_RoutesWifiEthernetAndCameraWithAuditLogs()
    {
        var (executor, camera, network, _, logger) = Create();
        camera.Add(CameraA, CameraDeviceState.Enabled);
        network.Add(WifiA, "Intel Wi-Fi", NetworkAdapterFamily.Wifi, NetworkAdapterState.Enabled, isActive: true);
        network.Add(EthernetA, "Realtek Ethernet", NetworkAdapterFamily.Ethernet, NetworkAdapterState.Enabled, isActive: true);

        var wifiOutcome = await executor.ExecuteAsync(Command("wifi.off"), CancellationToken.None);
        Assert.Equal(NetworkDeviceActionHandler.MechanismName, wifiOutcome.Mechanism);
        Assert.Equal(ActionStatus.Ok, wifiOutcome.Result.Status);
        Assert.Equal("1 disabled", wifiOutcome.Result.VerifiedState);
        Assert.Equal(NetworkAdapterState.Disabled, network.ReadState(WifiA));
        Assert.Equal(NetworkAdapterState.Enabled, network.ReadState(EthernetA));
        Assert.Equal(CameraDeviceState.Enabled, camera.ReadState(CameraA));

        var ethOutcome = await executor.ExecuteAsync(Command("ethernet.off"), CancellationToken.None);
        Assert.Equal(NetworkDeviceActionHandler.MechanismName, ethOutcome.Mechanism);
        Assert.Equal(ActionStatus.Ok, ethOutcome.Result.Status);
        Assert.Equal("1 disabled", ethOutcome.Result.VerifiedState);
        Assert.Equal(NetworkAdapterState.Disabled, network.ReadState(EthernetA));

        var camOutcome = await executor.ExecuteAsync(Command("camera.off"), CancellationToken.None);
        Assert.Equal(CameraDeviceActionHandler.MechanismName, camOutcome.Mechanism);
        Assert.Equal(ActionStatus.Ok, camOutcome.Result.Status);
        Assert.Equal("1 disabled", camOutcome.Result.VerifiedState);
        Assert.Equal(CameraDeviceState.Disabled, camera.ReadState(CameraA));

        var auditEntries = logger.Entries.Where(entry => entry.Event == "action.executed").ToArray();
        Assert.Equal(3, auditEntries.Length);
        Assert.Contains(auditEntries, entry => entry.Message is not null
            && entry.Message.Contains("wifi.off", StringComparison.Ordinal)
            && entry.Message.Contains("verified: 1 disabled", StringComparison.Ordinal));
        Assert.Contains(auditEntries, entry => entry.Message is not null
            && entry.Message.Contains("ethernet.off", StringComparison.Ordinal)
            && entry.Message.Contains("verified: 1 disabled", StringComparison.Ordinal));
        Assert.Contains(auditEntries, entry => entry.Message is not null
            && entry.Message.Contains("camera.off", StringComparison.Ordinal)
            && entry.Message.Contains("verified: 1 disabled", StringComparison.Ordinal));

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await executor.ExecuteAsync(Command("mic.off"), CancellationToken.None));
    }

    [Fact]
    public async Task RecoveryWorker_StartPublishesExecutorOwningCameraWifiAndEthernet()
    {
        using var directory = new StateTestDirectory();
        var logger = new StateRecordingLogger();
        var worker = new RecoveryWorker();

        var context = new ServiceWorkerContext
        {
            Logger = logger,
            Paths = new ServicePaths(directory.Root),
            StoppingToken = CancellationToken.None,
            Mode = ServiceMode.Interactive,
        };

        await worker.StartAsync(context, CancellationToken.None);
        try
        {
            var executor = ActionServices.Current;
            Assert.NotNull(executor);

            Assert.True(executor!.CanExecute("camera.off"));
            Assert.True(executor.CanExecute("wifi.off"));
            Assert.True(executor.CanExecute("wifi.on"));
            Assert.True(executor.CanExecute("wifi.toggle"));
            Assert.True(executor.CanExecute("ethernet.off"));
            Assert.True(executor.CanExecute("ethernet.on"));
            Assert.True(executor.CanExecute("ethernet.toggle"));

            Assert.False(executor.CanExecute("mic.off"));
            Assert.False(executor.CanExecute("bluetooth.off"));
            Assert.False(executor.CanExecute("panic.all"));
        }
        finally
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await worker.StopAsync(budget.Token);
        }

        Assert.Null(ActionServices.Current);
    }

    private sealed class FakeNetworkAdapterController : INetworkAdapterController
    {
        private readonly Dictionary<string, (NetworkAdapter Adapter, NetworkAdapterState State)> adapters =
            new(StringComparer.OrdinalIgnoreCase);

        public void Add(
            string instanceId,
            string description,
            NetworkAdapterFamily family,
            NetworkAdapterState state,
            bool isActive)
        {
            adapters[instanceId] = (
                new NetworkAdapter
                {
                    InstanceId = instanceId,
                    Description = description,
                    Family = family,
                    IsActive = isActive,
                },
                state);
        }

        public IReadOnlyList<NetworkAdapter> Enumerate() =>
            adapters.Values.Select(entry => entry.Adapter).ToArray();

        public NetworkAdapterState ReadState(string instanceId) =>
            adapters.TryGetValue(instanceId, out var entry) ? entry.State : NetworkAdapterState.Unknown;

        public ValueTask<NetworkAdapterChange> SetEnabledAsync(
            string instanceId,
            bool enabled,
            CancellationToken cancellationToken)
        {
            if (adapters.TryGetValue(instanceId, out var entry))
            {
                var nextState = enabled ? NetworkAdapterState.Enabled : NetworkAdapterState.Disabled;
                adapters[instanceId] = (entry.Adapter with { IsActive = enabled && entry.Adapter.IsActive }, nextState);
            }

            return ValueTask.FromResult(new NetworkAdapterChange
            {
                Started = true,
                ExitCode = 0,
                Detail = "exit 0",
            });
        }

        public ValueTask<NetworkAdapterState> WaitForStateAsync(
            string instanceId,
            NetworkAdapterState expected,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(ReadState(instanceId));

        public ValueTask<NetworkRecoveryCheck> WaitForRecoveryAsync(
            NetworkAdapter adapter,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new NetworkRecoveryCheck
            {
                IsLinkUp = true,
                HasDefaultGateway = true,
                HasDnsServers = true,
                Detail = "link up, default gateway and DNS ready",
            });
    }
}
