using DeviceControl.App.Windows.Recovery;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui;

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
}
