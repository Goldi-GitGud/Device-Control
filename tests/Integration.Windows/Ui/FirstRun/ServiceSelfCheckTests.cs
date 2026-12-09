using System.Text.Json;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Ui;
using DeviceControl.App.Windows.Ui.Devices;
using DeviceControl.App.Windows.Ui.FirstRun;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.FirstRun;

public sealed class ServiceSelfCheckTests
{
    private const string DefaultTrustedDir = @"C:\Program Files\DeviceControl\install";

    [Fact]
    public async Task RunAsync_WhenAllChecksSucceed_ReturnsAllPassReport()
    {
        var services = new StubSelfCheckServices
        {
            HardwareToReturn = CreateInventory(mic: 1, cam: 1, bt: 1, wifi: 1, eth: 0),
        };
        var probe = new StubStatusProbe(new ServiceStatusSnapshot
        {
            State = ServiceInstallState.Running,
            CanControl = true,
            ScriptsStaged = true,
            TrustedScriptsDirectory = DefaultTrustedDir,
            Detail = "Service 'DeviceControlService' is running (PID 4242).",
        });
        var validator = new ServiceScriptValidator(
            new ServiceScriptValidatorTests.StubPathSecurityChecker(true),
            DefaultTrustedDir);

        var statusPayload = JsonSerializer.SerializeToElement(
            new IpcStatusPayload
            {
                ServiceProcessId = 4242,
                StartedAtUtc = DateTimeOffset.UtcNow,
            },
            IpcJson.Options);

        var runner = new ServiceSelfCheckRunner(
            services,
            probe,
            validator,
            ipcStatusProbe: _ => ValueTask.FromResult(
                IpcClientResult.Answered(
                    IpcMessages.Success(
                        IpcMessages.Request("c1", IpcOperations.Status),
                        statusPayload))));

        var report = await runner.RunAsync(CancellationToken.None);

        Assert.Equal(SelfCheckSeverity.Pass, report.OverallSeverity);
        Assert.Equal(5, report.PassCount);
        Assert.Equal(0, report.WarningCount);
        Assert.Equal(0, report.FailCount);
        Assert.Contains("IPC v4, PID 4242", report.FormatSummaryText(), StringComparison.Ordinal);
        Assert.Contains("Mic: 1, Cam: 1, BT: 1, WiFi: 1, Eth: 0", report.FormatSummaryText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_WhenProtocolMismatchesOrServiceNotInstalled_SurfacesClearFailAndRemediation()
    {
        var services = new StubSelfCheckServices();
        var probe = new StubStatusProbe(new ServiceStatusSnapshot
        {
            State = ServiceInstallState.Running,
            CanControl = true,
            ScriptsStaged = true,
            TrustedScriptsDirectory = DefaultTrustedDir,
            Detail = "Service 'DeviceControlService' is running (PID 100).",
        });
        var validator = new ServiceScriptValidator(
            new ServiceScriptValidatorTests.StubPathSecurityChecker(true),
            DefaultTrustedDir);

        var mismatchRunner = new ServiceSelfCheckRunner(
            services,
            probe,
            validator,
            ipcStatusProbe: _ => ValueTask.FromResult(
                IpcClientResult.Failed(
                    IpcClientFailureKind.Protocol,
                    "DeviceControlService is running an incompatible IPC protocol version (Protocol version 3 is not supported). Upgrade the installed service.")));

        var mismatchReport = await mismatchRunner.RunAsync(CancellationToken.None);

        Assert.Equal(SelfCheckSeverity.Fail, mismatchReport.OverallSeverity);
        var ipcItem = Assert.Single(mismatchReport.Items, i => i.Name == "Service IPC & Protocol");
        Assert.Equal(SelfCheckSeverity.Fail, ipcItem.Severity);
        Assert.Contains("incompatible IPC protocol version", ipcItem.Summary, StringComparison.Ordinal);
        Assert.Contains("install-service.ps1", ipcItem.Remediation!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_InPortableMode_SkipsServiceAndIpcChecksCleanly()
    {
        var services = new StubSelfCheckServices
        {
            IsPortableMode = true,
            HardwareToReturn = CreateInventory(mic: 2, cam: 0, bt: 1, wifi: 0, eth: 0, camWarning: "Simulated warning"),
        };
        var probe = new StubStatusProbe(new ServiceStatusSnapshot
        {
            State = ServiceInstallState.NotInstalled,
            CanControl = false,
            ScriptsStaged = false,
            TrustedScriptsDirectory = DefaultTrustedDir,
        });
        var validator = new ServiceScriptValidator(
            new ServiceScriptValidatorTests.StubPathSecurityChecker(false),
            DefaultTrustedDir);

        var ipcCalled = false;
        var runner = new ServiceSelfCheckRunner(
            services,
            probe,
            validator,
            ipcStatusProbe: _ =>
            {
                ipcCalled = true;
                throw new InvalidOperationException("Should not probe IPC in portable mode.");
            });

        var report = await runner.RunAsync(CancellationToken.None);

        Assert.False(ipcCalled);
        Assert.Equal(SelfCheckSeverity.Warning, report.OverallSeverity);
        Assert.Equal(0, report.FailCount);
        Assert.Equal(3, report.Items.Count(i => i.Severity == SelfCheckSeverity.Info));
        Assert.Contains("Simulated warning", report.FormatSummaryText(), StringComparison.Ordinal);
    }

    private static HardwareInventorySnapshot CreateInventory(
        int mic,
        int cam,
        int bt,
        int wifi,
        int eth,
        string? camWarning = null)
    {
        HardwareFamilyInventory MakeFamily(ConfigDeviceKind kind, int count, string? warning = null) =>
            new(
                kind,
                Enumerable.Range(1, count)
                    .Select(idx => new HardwareDeviceEntry($"{kind}-{idx}", $"{kind} {idx}", "Ready"))
                    .ToArray(),
                warning);

        var dict = new Dictionary<ConfigDeviceKind, HardwareFamilyInventory>
        {
            [ConfigDeviceKind.Microphone] = MakeFamily(ConfigDeviceKind.Microphone, mic),
            [ConfigDeviceKind.Camera] = MakeFamily(ConfigDeviceKind.Camera, cam, camWarning),
            [ConfigDeviceKind.Bluetooth] = MakeFamily(ConfigDeviceKind.Bluetooth, bt),
            [ConfigDeviceKind.Wifi] = MakeFamily(ConfigDeviceKind.Wifi, wifi),
            [ConfigDeviceKind.Ethernet] = MakeFamily(ConfigDeviceKind.Ethernet, eth),
        };

        return new HardwareInventorySnapshot(dict, DateTimeOffset.UtcNow);
    }

    private sealed class StubStatusProbe(ServiceStatusSnapshot snapshot) : IServiceStatusProbe
    {
        public ServiceStatusSnapshot Probe() => snapshot;
    }

    private sealed class StubSelfCheckServices : ISettingsHostServices
    {
        private readonly FakeSettingsHostServices inner = new();

        public HardwareInventorySnapshot HardwareToReturn { get; set; } = HardwareInventorySnapshot.Empty;

        public bool IsPortableMode
        {
            get => inner.IsPortableMode;
            set => inner.IsPortableMode = value;
        }

        public string ConfigPath => inner.ConfigPath;
        public string AppLogDirectory => inner.AppLogDirectory;
        public string ServiceLogDirectory => inner.ServiceLogDirectory;
        public ActionStatusTracker StatusTracker => inner.StatusTracker;
        public IHotkeyConflictChecker ConflictChecker => inner.ConflictChecker;
        public ConfigLoadResult LoadConfig() => inner.LoadConfig();
        public ConfigLoadResult ValidateConfig(ConfigDocument draft) => inner.ValidateConfig(draft);
        public SettingsSaveOutcome SaveAndReload(ConfigDocument draft) => inner.SaveAndReload(draft);
        public Task<ActionResult> RunActionAsync(string actionId, string trigger, CancellationToken cancellationToken) =>
            inner.RunActionAsync(actionId, trigger, cancellationToken);
        public ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken) =>
            inner.RestoreAllAsync(cancellationToken);
        public Task<HardwareInventorySnapshot> ProbeHardwareAsync(CancellationToken cancellationToken) =>
            Task.FromResult(HardwareToReturn);
    }
}
