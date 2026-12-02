using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Obs;

public sealed class ObsPrivacyActionHandlerProvider : IActionHandlerProvider, IDisposable
{
    private readonly object gate = new();
    private readonly string settingsPath;
    private readonly IObsSceneClient? client;
    private ObsPrivacyActionHandler? handler;

    public ObsPrivacyActionHandlerProvider()
        : this(AppPaths.DefaultObsSettingsPath, null)
    {
    }

    internal ObsPrivacyActionHandlerProvider(string settingsPath, IObsSceneClient? client = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        this.settingsPath = settingsPath;
        this.client = client;
    }

    public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(config);

        var shared = GetOrCreateHandler();
        registry.Register(ObsPrivacyActionHandler.OffActionId, shared);
        registry.Register(ObsPrivacyActionHandler.OnActionId, shared);
        registry.Register(ObsPrivacyActionHandler.ToggleActionId, shared);

        TrayDiagnostics.Write("obs handlers registered: obs-websocket-v5");
    }

    public void Dispose()
    {
        ObsPrivacyActionHandler? current;
        lock (gate)
        {
            current = handler;
            handler = null;
        }

        current?.Dispose();
    }

    private ObsPrivacyActionHandler GetOrCreateHandler()
    {
        lock (gate)
        {
            return handler ??= new ObsPrivacyActionHandler(settingsPath, client, TrayDiagnostics.Write);
        }
    }
}
