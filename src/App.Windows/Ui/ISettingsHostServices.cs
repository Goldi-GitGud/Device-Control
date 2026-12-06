using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Ui.Devices;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui;

public sealed record ShareMirrorMonitorChoice(string? DeviceName, string Label, bool IsPrimary);

public interface ISettingsHostServices
{
    string ConfigPath { get; }

    string AppLogDirectory { get; }

    string ServiceLogDirectory { get; }

    ActionStatusTracker StatusTracker { get; }

    IHotkeyConflictChecker ConflictChecker { get; }

    ConfigLoadResult LoadConfig();

    ConfigLoadResult ValidateConfig(ConfigDocument draft);

    SettingsSaveOutcome SaveAndReload(ConfigDocument draft);

    Task<ActionResult> RunActionAsync(string actionId, string trigger, CancellationToken cancellationToken);

    ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken);

    bool IsPortableMode => false;

    Task<HardwareInventorySnapshot> ProbeHardwareAsync(CancellationToken cancellationToken) =>
        Task.FromResult(HardwareInventorySnapshot.Empty);

    bool IsShareMirrorOpen => false;

    event Action<bool>? ShareMirrorChanged
    {
        add { }
        remove { }
    }

    IReadOnlyList<ShareMirrorMonitorChoice> GetShareMirrorMonitors() =>
        [new ShareMirrorMonitorChoice(null, "Primary monitor (default)", true)];

    bool ToggleShareMirror(string? monitorDeviceName = null) => false;

    void SetShareMirrorMonitor(string? monitorDeviceName)
    {
    }
}
