using DeviceControl.App.Windows.Actions.Screen.Graphics;
using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Ui.Devices;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui;

public sealed class AppHostSettingsServices : ISettingsHostServices
{
    private readonly AppHost host;
    private readonly Func<string, string, CancellationToken, Task<ActionResult>> runActionAsync;
    private readonly IHotkeyConflictChecker conflictChecker;
    private readonly IHardwareInventoryProbe hardwareProbe;
    private readonly string appLogDirectory;
    private readonly string serviceLogDirectory;

    public AppHostSettingsServices(
        AppHost host,
        Func<string, string, CancellationToken, Task<ActionResult>> runActionAsync,
        IHotkeyConflictChecker? conflictChecker = null,
        string? appLogDirectory = null,
        string? serviceLogDirectory = null,
        IHardwareInventoryProbe? hardwareProbe = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(runActionAsync);

        this.host = host;
        this.runActionAsync = runActionAsync;
        this.conflictChecker = conflictChecker ?? new Win32HotkeyConflictChecker();
        this.hardwareProbe = hardwareProbe ?? new WindowsHardwareInventoryProbe();
        this.appLogDirectory = appLogDirectory ?? AppPaths.LogDirectory;
        this.serviceLogDirectory = serviceLogDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "DeviceControl",
            "logs");
    }

    public string ConfigPath => host.ConfigPath;

    public string AppLogDirectory => appLogDirectory;

    public string ServiceLogDirectory => serviceLogDirectory;

    public ActionStatusTracker StatusTracker => host.StatusTracker;

    public bool IsPortableMode => host.IsPortableMode;

    public IHotkeyConflictChecker ConflictChecker => conflictChecker;

    public ConfigLoadResult LoadConfig() => ConfigLoader.LoadFile(host.ConfigPath);

    public ConfigLoadResult ValidateConfig(ConfigDocument draft) => SettingsDocumentValidation.Validate(draft);

    public SettingsSaveOutcome SaveAndReload(ConfigDocument draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var save = ConfigWriter.Save(host.ConfigPath, draft);
        if (!save.IsSuccess)
        {
            return IsIoSaveFailure(save.Errors)
                ? SettingsSaveOutcome.SaveFailed(save.Errors)
                : SettingsSaveOutcome.ValidationFailed(save.Errors);
        }

        var reload = host.Reload();
        if (!reload.Success)
        {
            return SettingsSaveOutcome.ReloadFailed(reload);
        }

        return SettingsSaveOutcome.Succeeded(reload);
    }

    public Task<ActionResult> RunActionAsync(
        string actionId,
        string trigger,
        CancellationToken cancellationToken) =>
        runActionAsync(actionId, trigger, cancellationToken);

    public ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken) =>
        host.RestoreAllAsync(cancellationToken);

    public Task<HardwareInventorySnapshot> ProbeHardwareAsync(CancellationToken cancellationToken) =>
        hardwareProbe.ProbeAsync(cancellationToken);

    public bool IsShareMirrorOpen => host.IsShareMirrorOpen;

    public event Action<bool>? ShareMirrorChanged
    {
        add => host.ShareMirrorChanged += value;
        remove => host.ShareMirrorChanged -= value;
    }

    public IReadOnlyList<ShareMirrorMonitorChoice> GetShareMirrorMonitors()
    {
        var choices = new List<ShareMirrorMonitorChoice>
        {
            new(null, "Primary monitor (default)", true),
        };

        try
        {
            foreach (var monitor in MonitorEnumerator.Enumerate())
            {
                choices.Add(new ShareMirrorMonitorChoice(
                    monitor.DeviceName,
                    monitor.FriendlyName,
                    monitor.IsPrimary));
            }
        }
        catch (Exception)
        {
        }

        return choices;
    }

    public bool ToggleShareMirror(string? monitorDeviceName = null) =>
        host.ToggleShareMirror(monitorDeviceName);

    public void SetShareMirrorMonitor(string? monitorDeviceName) =>
        host.SetShareMirrorMonitor(monitorDeviceName);

    private static bool IsIoSaveFailure(IReadOnlyList<ConfigError> errors)
    {
        foreach (var error in errors)
        {
            if (!string.Equals(error.Path, "$", StringComparison.Ordinal))
            {
                continue;
            }

            if (error.Message.Contains("access denied", StringComparison.OrdinalIgnoreCase)
                || error.Message.Contains("could not be written", StringComparison.OrdinalIgnoreCase)
                || error.Message.Contains("directory not found", StringComparison.OrdinalIgnoreCase)
                || error.Message.Contains("path", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
