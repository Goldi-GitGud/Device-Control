using DeviceControl.App.Windows.Recovery;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui;

/// <summary>
/// Host capabilities exposed to the settings shell and its pages.
/// </summary>
public interface ISettingsHostServices
{
    /// <summary>Path to the active configuration file.</summary>
    string ConfigPath { get; }

    /// <summary>Directory containing user-session application logs.</summary>
    string AppLogDirectory { get; }

    /// <summary>Directory containing Windows service logs.</summary>
    string ServiceLogDirectory { get; }

    /// <summary>Live verified device-family status tracker.</summary>
    ActionStatusTracker StatusTracker { get; }

    /// <summary>Checks whether hotkey combos conflict with other applications.</summary>
    IHotkeyConflictChecker ConflictChecker { get; }

    /// <summary>Loads and validates the configuration file from disk.</summary>
    ConfigLoadResult LoadConfig();

    /// <summary>Validates an in-memory configuration draft against the Core schema.</summary>
    ConfigLoadResult ValidateConfig(ConfigDocument draft);

    /// <summary>Persists <paramref name="draft"/> atomically and reloads the running host.</summary>
    SettingsSaveOutcome SaveAndReload(ConfigDocument draft);

    /// <summary>Dispatches a semantic action on behalf of a settings page.</summary>
    Task<ActionResult> RunActionAsync(string actionId, string trigger, CancellationToken cancellationToken);

    /// <summary>Triggers a manual restore-all pass through the host recovery channel.</summary>
    ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken);
}
