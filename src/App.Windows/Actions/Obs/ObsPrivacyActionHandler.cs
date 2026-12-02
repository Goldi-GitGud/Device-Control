using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;

namespace DeviceControl.App.Windows.Actions.Obs;

public sealed class ObsPrivacyActionHandler : IActionHandler, IDisposable
{
    public const string MechanismName = "obs-websocket-v5";
    public const string OffActionId = ConfigActionCatalog.ObsPrivacyOff;
    public const string OnActionId = ConfigActionCatalog.ObsPrivacyOn;
    public const string ToggleActionId = ConfigActionCatalog.ObsPrivacyToggle;

    private readonly string settingsPath;
    private readonly IObsSceneClient client;
    private readonly Action<string> diagnostics;
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? previousSceneName;
    private int disposed;

    public ObsPrivacyActionHandler(
        string? settingsPath = null,
        IObsSceneClient? client = null,
        Action<string>? diagnostics = null)
    {
        this.settingsPath = string.IsNullOrWhiteSpace(settingsPath)
            ? AppPaths.DefaultObsSettingsPath
            : settingsPath;
        this.client = client ?? new ObsWebSocketClient();
        this.diagnostics = diagnostics ?? (_ => { });
    }

    public string Mechanism => MechanismName;

    public async ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (Volatile.Read(ref disposed) != 0)
        {
            return ActionHandlerResult.Failed("OBS privacy handler is disposed.");
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                return ActionHandlerResult.Failed("OBS privacy handler is disposed.");
            }

            var load = ObsSettingsStore.LoadOrDefault(settingsPath);
            if (!string.IsNullOrWhiteSpace(load.Warning))
            {
                diagnostics($"obs settings warning: {load.Warning}");
            }

            var settings = load.Settings;
            if (!settings.TryValidate(out var validationError))
            {
                return ActionHandlerResult.Failed(validationError!);
            }

            if (!ObsSettingsStore.TryUnprotectPassword(settings.ProtectedPasswordBase64, out var password, out var decryptError))
            {
                return ActionHandlerResult.Failed(decryptError!);
            }

            return context.ActionId switch
            {
                OffActionId => await ActivatePrivacySceneAsync(settings, password, cancellationToken).ConfigureAwait(false),
                OnActionId => await RestorePreviousSceneAsync(settings, password, cancellationToken).ConfigureAwait(false),
                ToggleActionId => await TogglePrivacySceneAsync(settings, password, cancellationToken).ConfigureAwait(false),
                _ => ActionHandlerResult.Failed($"Unsupported OBS action '{context.ActionId}'."),
            };
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        gate.Dispose();
    }

    private async Task<ActionHandlerResult> ActivatePrivacySceneAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken)
    {
        var privacyScene = settings.PrivacySceneName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(privacyScene))
        {
            return ActionHandlerResult.Failed(
                "No OBS Privacy Scene is configured.",
                "Open Settings -> Appearance -> OBS Scene... and enter your Privacy Scene name.");
        }

        var current = await client.GetCurrentSceneAsync(settings, password, cancellationToken).ConfigureAwait(false);
        if (!current.IsSuccess)
        {
            return ActionHandlerResult.Failed(current.ErrorMessage!, current.Detail);
        }

        var currentScene = current.Value!;
        if (string.Equals(currentScene, privacyScene, StringComparison.Ordinal))
        {
            return ActionHandlerResult.Ok(
                $"obs privacy active ({privacyScene})",
                $"OBS is already on Privacy Scene '{privacyScene}'.");
        }

        return await SwitchToPrivacySceneAsync(settings, password, currentScene, privacyScene, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<ActionHandlerResult> RestorePreviousSceneAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken)
    {
        var privacyScene = settings.PrivacySceneName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(privacyScene))
        {
            return ActionHandlerResult.Failed(
                "No OBS Privacy Scene is configured.",
                "Open Settings -> Appearance -> OBS Scene... and enter your Privacy Scene name.");
        }

        var current = await client.GetCurrentSceneAsync(settings, password, cancellationToken).ConfigureAwait(false);
        if (!current.IsSuccess)
        {
            return ActionHandlerResult.Failed(current.ErrorMessage!, current.Detail);
        }

        var currentScene = current.Value!;
        if (!string.Equals(currentScene, privacyScene, StringComparison.Ordinal))
        {
            previousSceneName = null;
            return ActionHandlerResult.Ok(
                $"obs scene active ({currentScene})",
                $"OBS is already on scene '{currentScene}'.");
        }

        return await RestorePreviousSceneFromKnownSceneAsync(settings, password, privacyScene, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<ActionHandlerResult> TogglePrivacySceneAsync(
        ObsPrivacySettings settings,
        string? password,
        CancellationToken cancellationToken)
    {
        var privacyScene = settings.PrivacySceneName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(privacyScene))
        {
            return ActionHandlerResult.Failed(
                "No OBS Privacy Scene is configured.",
                "Open Settings -> Appearance -> OBS Scene... and enter your Privacy Scene name.");
        }

        var current = await client.GetCurrentSceneAsync(settings, password, cancellationToken).ConfigureAwait(false);
        if (!current.IsSuccess)
        {
            return ActionHandlerResult.Failed(current.ErrorMessage!, current.Detail);
        }

        var currentScene = current.Value!;
        if (string.Equals(currentScene, privacyScene, StringComparison.Ordinal))
        {
            return await RestorePreviousSceneFromKnownSceneAsync(
                    settings,
                    password,
                    privacyScene,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return await SwitchToPrivacySceneAsync(settings, password, currentScene, privacyScene, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<ActionHandlerResult> SwitchToPrivacySceneAsync(
        ObsPrivacySettings settings,
        string? password,
        string currentScene,
        string privacyScene,
        CancellationToken cancellationToken)
    {
        var switchResult = await client.SetCurrentSceneAsync(settings, password, privacyScene, cancellationToken)
            .ConfigureAwait(false);
        if (!switchResult.IsSuccess)
        {
            return ActionHandlerResult.Failed(switchResult.ErrorMessage!, switchResult.Detail);
        }

        previousSceneName = currentScene;
        diagnostics($"obs switched '{currentScene}' -> '{privacyScene}'");
        return ActionHandlerResult.Ok(
            $"obs privacy active ({privacyScene})",
            $"Switched OBS from '{currentScene}' to Privacy Scene '{privacyScene}'.");
    }

    private async Task<ActionHandlerResult> RestorePreviousSceneFromKnownSceneAsync(
        ObsPrivacySettings settings,
        string? password,
        string privacyScene,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(previousSceneName))
        {
            return ActionHandlerResult.Failed(
                "No previous OBS scene was recorded to restore.",
                "Switch scenes manually in OBS or activate the Privacy Scene via Device Control first.");
        }

        var targetScene = previousSceneName;
        var switchResult = await client.SetCurrentSceneAsync(settings, password, targetScene, cancellationToken)
            .ConfigureAwait(false);
        if (!switchResult.IsSuccess)
        {
            return ActionHandlerResult.Failed(switchResult.ErrorMessage!, switchResult.Detail);
        }

        previousSceneName = null;
        diagnostics($"obs restored '{privacyScene}' -> '{targetScene}'");
        return ActionHandlerResult.Ok(
            $"obs scene active ({targetScene})",
            $"Restored OBS scene to '{targetScene}'.");
    }
}
