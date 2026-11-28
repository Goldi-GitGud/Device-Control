using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.App.Windows.Recovery;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;

namespace DeviceControl.App.Windows.Ui;

/// <summary>
/// Production <see cref="ISettingsHostServices"/> implementation backed by <see cref="AppHost"/>.
/// </summary>
public sealed class AppHostSettingsServices : ISettingsHostServices
{
    private readonly AppHost host;
    private readonly Func<string, string, CancellationToken, Task<ActionResult>> runActionAsync;
    private readonly IHotkeyConflictChecker conflictChecker;
    private readonly string appLogDirectory;
    private readonly string serviceLogDirectory;

    /// <summary>
    /// Initializes host services around an active <see cref="AppHost"/> instance.
    /// </summary>
    public AppHostSettingsServices(
        AppHost host,
        Func<string, string, CancellationToken, Task<ActionResult>> runActionAsync,
        IHotkeyConflictChecker? conflictChecker = null,
        string? appLogDirectory = null,
        string? serviceLogDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(runActionAsync);

        this.host = host;
        this.runActionAsync = runActionAsync;
        this.conflictChecker = conflictChecker ?? new Win32HotkeyConflictChecker();
        this.appLogDirectory = appLogDirectory ?? AppPaths.LogDirectory;
        this.serviceLogDirectory = serviceLogDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "DeviceControl",
            "logs");
    }

    /// <inheritdoc />
    public string ConfigPath => host.ConfigPath;

    /// <inheritdoc />
    public string AppLogDirectory => appLogDirectory;

    /// <inheritdoc />
    public string ServiceLogDirectory => serviceLogDirectory;

    /// <inheritdoc />
    public ActionStatusTracker StatusTracker => host.StatusTracker;

    /// <inheritdoc />
    public IHotkeyConflictChecker ConflictChecker => conflictChecker;

    /// <inheritdoc />
    public ConfigLoadResult LoadConfig() => ConfigLoader.LoadFile(host.ConfigPath);

    /// <inheritdoc />
    public ConfigLoadResult ValidateConfig(ConfigDocument draft) => SettingsDocumentValidation.Validate(draft);

    /// <inheritdoc />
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

    /// <inheritdoc />
    public Task<ActionResult> RunActionAsync(
        string actionId,
        string trigger,
        CancellationToken cancellationToken) =>
        runActionAsync(actionId, trigger, cancellationToken);

    /// <inheritdoc />
    public ValueTask<RecoveryRestoreOutcome> RestoreAllAsync(CancellationToken cancellationToken) =>
        host.RestoreAllAsync(cancellationToken);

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
