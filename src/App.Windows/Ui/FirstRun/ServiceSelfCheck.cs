using System.Text;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.App.Windows.Ui.Devices;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.FirstRun;

public enum SelfCheckSeverity
{
    Pass = 0,

    Warning = 1,

    Fail = 2,

    Info = 3,
}

public sealed record SelfCheckItem(
    string Name,
    SelfCheckSeverity Severity,
    string Summary,
    string? Remediation = null);

public sealed record SelfCheckReport(
    DateTimeOffset CheckedAtUtc,
    IReadOnlyList<SelfCheckItem> Items)
{
    public int PassCount => Items.Count(i => i.Severity == SelfCheckSeverity.Pass);

    public int WarningCount => Items.Count(i => i.Severity == SelfCheckSeverity.Warning);

    public int FailCount => Items.Count(i => i.Severity == SelfCheckSeverity.Fail);

    public SelfCheckSeverity OverallSeverity =>
        FailCount > 0
            ? SelfCheckSeverity.Fail
            : WarningCount > 0
                ? SelfCheckSeverity.Warning
                : SelfCheckSeverity.Pass;

    public string FormatSummaryText()
    {
        var sb = new StringBuilder();
        var overallLabel = OverallSeverity switch
        {
            SelfCheckSeverity.Pass => "All checks passed",
            SelfCheckSeverity.Warning => $"Passed with {WarningCount} warning(s)",
            _ => $"{FailCount} failure(s), {WarningCount} warning(s)",
        };

        sb.Append(overallLabel)
          .Append(" (checked ")
          .Append(CheckedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"))
          .Append(')')
          .AppendLine();

        foreach (var item in Items)
        {
            var tag = item.Severity switch
            {
                SelfCheckSeverity.Pass => "PASS",
                SelfCheckSeverity.Warning => "WARN",
                SelfCheckSeverity.Fail => "FAIL",
                _ => "INFO",
            };

            sb.Append('[')
              .Append(tag)
              .Append("] ")
              .Append(item.Name)
              .Append(": ")
              .Append(item.Summary)
              .AppendLine();

            if (!string.IsNullOrWhiteSpace(item.Remediation))
            {
                sb.Append("       Fix: ")
                  .Append(item.Remediation)
                  .AppendLine();
            }
        }

        return sb.ToString().TrimEnd();
    }
}

public interface IServiceSelfCheckRunner
{
    Task<SelfCheckReport> RunAsync(CancellationToken cancellationToken);
}

public sealed class ServiceSelfCheckRunner : IServiceSelfCheckRunner
{
    private static readonly ConfigDeviceKind[] HardwareFamilies =
    [
        ConfigDeviceKind.Microphone,
        ConfigDeviceKind.Camera,
        ConfigDeviceKind.Bluetooth,
        ConfigDeviceKind.Wifi,
        ConfigDeviceKind.Ethernet,
    ];

    private readonly ISettingsHostServices services;
    private readonly IServiceStatusProbe statusProbe;
    private readonly ServiceScriptValidator scriptValidator;
    private readonly Func<CancellationToken, ValueTask<IpcClientResult>> ipcStatusProbe;
    private readonly TimeProvider timeProvider;

    public ServiceSelfCheckRunner(
        ISettingsHostServices services,
        IServiceStatusProbe statusProbe,
        ServiceScriptValidator scriptValidator,
        Func<CancellationToken, ValueTask<IpcClientResult>>? ipcStatusProbe = null,
        TimeProvider? timeProvider = null)
    {
        this.services = services ?? throw new ArgumentNullException(nameof(services));
        this.statusProbe = statusProbe ?? throw new ArgumentNullException(nameof(statusProbe));
        this.scriptValidator = scriptValidator ?? throw new ArgumentNullException(nameof(scriptValidator));
        this.ipcStatusProbe = ipcStatusProbe ?? DefaultProbeIpcStatusAsync;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<SelfCheckReport> RunAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var items = new List<SelfCheckItem>(5)
        {
            CheckConfiguration(),
        };

        var serviceSnapshot = statusProbe.Probe();
        items.Add(CheckServiceInstallState(serviceSnapshot));
        items.Add(await CheckServiceIpcAsync(serviceSnapshot, cancellationToken).ConfigureAwait(false));
        items.Add(CheckInstallScripts(serviceSnapshot));
        items.Add(await CheckHardwareVisibilityAsync(cancellationToken).ConfigureAwait(false));

        return new SelfCheckReport(timeProvider.GetUtcNow(), items);
    }

    private SelfCheckItem CheckConfiguration()
    {
        try
        {
            var load = services.LoadConfig();
            if (load.IsSuccess && load.Config is { } cfg)
            {
                var profileCount = cfg.GetProfiles().Count;
                return new SelfCheckItem(
                    "Configuration",
                    SelfCheckSeverity.Pass,
                    $"Valid ({cfg.Triggers.Count} trigger(s), {cfg.Actions.Count} action(s), {profileCount} profile(s)).");
            }

            var firstError = load.Errors.Count > 0 ? load.Errors[0].ToString() : "Validation failed.";
            return new SelfCheckItem(
                "Configuration",
                SelfCheckSeverity.Fail,
                $"Invalid ({load.Errors.Count} error(s): {firstError})",
                "Open Shortcuts or Lockdown to fix validation errors, or restore default config.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SelfCheckItem(
                "Configuration",
                SelfCheckSeverity.Fail,
                $"Could not load config: {ex.Message}",
                "Verify config file readability in AppData\\Local\\DeviceControl.");
        }
    }

    private SelfCheckItem CheckServiceInstallState(ServiceStatusSnapshot snapshot)
    {
        if (services.IsPortableMode)
        {
            return new SelfCheckItem(
                "Windows Service",
                SelfCheckSeverity.Info,
                "Skipped (portable mode runs without DeviceControlService).");
        }

        return snapshot.State switch
        {
            ServiceInstallState.Running => new SelfCheckItem(
                "Windows Service",
                SelfCheckSeverity.Pass,
                snapshot.Detail),

            ServiceInstallState.Stopped
                or ServiceInstallState.StartPending
                or ServiceInstallState.StopPending
                or ServiceInstallState.Paused => new SelfCheckItem(
                    "Windows Service",
                    SelfCheckSeverity.Warning,
                    snapshot.Detail,
                    "Click Repair Service (Admin) or start DeviceControlService."),

            _ => new SelfCheckItem(
                "Windows Service",
                SelfCheckSeverity.Fail,
                snapshot.Detail,
                "Run elevated tools\\install\\install-service.ps1 to install or repair the service."),
        };
    }

    private async Task<SelfCheckItem> CheckServiceIpcAsync(
        ServiceStatusSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        if (services.IsPortableMode)
        {
            return new SelfCheckItem(
                "Service IPC & Protocol",
                SelfCheckSeverity.Info,
                "Skipped (portable mode disables background service IPC).");
        }

        if (snapshot.State is ServiceInstallState.NotInstalled or ServiceInstallState.Stopped)
        {
            return new SelfCheckItem(
                "Service IPC & Protocol",
                SelfCheckSeverity.Warning,
                "Skipped because DeviceControlService is not running.",
                "Install or start DeviceControlService to verify IPC connectivity.");
        }

        IpcClientResult result;
        try
        {
            result = await ipcStatusProbe(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SelfCheckItem(
                "Service IPC & Protocol",
                SelfCheckSeverity.Fail,
                $"IPC probe failed: {ex.Message}",
                "Check that DeviceControlService is running cleanly and accessible.");
        }

        if (!result.IsAnswered)
        {
            return new SelfCheckItem(
                "Service IPC & Protocol",
                SelfCheckSeverity.Fail,
                result.FailureMessage ?? "The service did not answer.",
                "Verify DeviceControlService is running or run elevated tools\\install\\install-service.ps1 (without -RepairInstalled).");
        }

        if (!result.IsSuccess)
        {
            var errMsg = result.ServiceError?.Message ?? "Service refused status check.";
            return new SelfCheckItem(
                "Service IPC & Protocol",
                SelfCheckSeverity.Fail,
                errMsg,
                "Reinstall the service via elevated tools\\install\\install-service.ps1 (without -RepairInstalled).");
        }

        if (!IpcPayload.TryRead(result.Response!.Payload, out IpcStatusPayload? payload, out var problem)
            || payload is null)
        {
            return new SelfCheckItem(
                "Service IPC & Protocol",
                SelfCheckSeverity.Fail,
                $"Service status reply could not be parsed: {problem}",
                "Ensure app and service binaries are from the same build version.");
        }

        return new SelfCheckItem(
            "Service IPC & Protocol",
            SelfCheckSeverity.Pass,
            $"Connected (IPC v{IpcProtocol.Version}, PID {payload.ServiceProcessId}).");
    }

    private SelfCheckItem CheckInstallScripts(ServiceStatusSnapshot snapshot)
    {
        if (services.IsPortableMode)
        {
            return new SelfCheckItem(
                "Install Security & Scripts",
                SelfCheckSeverity.Info,
                "Skipped (portable mode does not manage Program Files install scripts).");
        }

        if (scriptValidator.TryBuildSpec(ServiceManagementOperation.Repair, out _, out var reason))
        {
            return new SelfCheckItem(
                "Install Security & Scripts",
                SelfCheckSeverity.Pass,
                $"Admin-owned scripts verified in '{snapshot.TrustedScriptsDirectory}'.");
        }

        if (!snapshot.ScriptsStaged)
        {
            return snapshot.State == ServiceInstallState.Running
                ? new SelfCheckItem(
                    "Install Security & Scripts",
                    SelfCheckSeverity.Warning,
                    $"Staged scripts were not found in '{snapshot.TrustedScriptsDirectory}'.",
                    "Run elevated tools\\install\\install-service.ps1 from the repo to stage scripts cleanly.")
                : new SelfCheckItem(
                    "Install Security & Scripts",
                    SelfCheckSeverity.Info,
                    $"Not staged yet in '{snapshot.TrustedScriptsDirectory}'.",
                    "Run elevated tools\\install\\install-service.ps1 for initial installation.");
        }

        return new SelfCheckItem(
            "Install Security & Scripts",
            SelfCheckSeverity.Fail,
            reason,
            "Re-run elevated tools\\install\\install-service.ps1 to restore Program Files ACLs.");
    }

    private async Task<SelfCheckItem> CheckHardwareVisibilityAsync(CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await services.ProbeHardwareAsync(cancellationToken).ConfigureAwait(false);
            var counts = new List<string>(HardwareFamilies.Length);
            var warnings = new List<string>();

            foreach (var family in HardwareFamilies)
            {
                var info = snapshot.GetFamily(family);
                counts.Add($"{ShortFamilyLabel(family)}: {info.Devices.Count}");
                if (info.HasWarning)
                {
                    warnings.Add($"{ShortFamilyLabel(family)} ({info.Warning})");
                }
            }

            if (warnings.Count > 0)
            {
                return new SelfCheckItem(
                    "Hardware Visibility",
                    SelfCheckSeverity.Warning,
                    $"{string.Join(", ", counts)}; warnings: {string.Join("; ", warnings)}.",
                    "Review Settings -> Hardware for per-family warnings or driver status.");
            }

            return new SelfCheckItem(
                "Hardware Visibility",
                SelfCheckSeverity.Pass,
                string.Join(", ", counts) + ".");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SelfCheckItem(
                "Hardware Visibility",
                SelfCheckSeverity.Warning,
                $"Hardware inventory probe failed: {ex.Message}");
        }
    }

    private static string ShortFamilyLabel(ConfigDeviceKind family) =>
        family switch
        {
            ConfigDeviceKind.Microphone => "Mic",
            ConfigDeviceKind.Camera => "Cam",
            ConfigDeviceKind.Bluetooth => "BT",
            ConfigDeviceKind.Wifi => "WiFi",
            ConfigDeviceKind.Ethernet => "Eth",
            _ => family.ToString(),
        };

    private static async ValueTask<IpcClientResult> DefaultProbeIpcStatusAsync(CancellationToken cancellationToken)
    {
        var options = new IpcClientOptions
        {
            PipeName = IpcClientOptions.Default.PipeName,
            ConnectTimeout = TimeSpan.FromSeconds(2),
            RequestTimeout = TimeSpan.FromSeconds(3),
            PersistConnection = false,
            RequirePrivilegedServer = true,
        };

        await using var client = new IpcClient(options, NullIpcLogger.Instance);
        return await client.StatusAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed class NullIpcLogger : ILogger
    {
        public static NullIpcLogger Instance { get; } = new();

        public LogLevel MinimumLevel => LogLevel.Off;

        public bool IsEnabled(LogLevel level) => false;

        public void Log(LogEntry entry)
        {
        }

        public void Log(LogLevel level, string message, string? eventName = null)
        {
        }

        public void Trace(string message, string? eventName = null)
        {
        }

        public void Debug(string message, string? eventName = null)
        {
        }

        public void Info(string message, string? eventName = null)
        {
        }

        public void Warning(string message, string? eventName = null)
        {
        }

        public void Error(string message, string? eventName = null)
        {
        }

        public void Flush()
        {
        }
    }
}
