using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Screen;

public sealed class PrivacyCurtainActionHandlerProvider : IActionHandlerProvider, IDisposable
{
    private readonly object gate = new();
    private readonly Func<IPrivacyCurtainSurface> surfaceFactory;
    private PrivacyCurtainActionHandler? handler;

    public PrivacyCurtainActionHandlerProvider()
        : this(static () => new WindowsPrivacyCurtainSurface(TrayDiagnostics.Write))
    {
    }

    internal PrivacyCurtainActionHandlerProvider(IPrivacyCurtainSurface surface)
        : this(() => surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
    }

    private PrivacyCurtainActionHandlerProvider(Func<IPrivacyCurtainSurface> surfaceFactory)
    {
        this.surfaceFactory = surfaceFactory;
    }

    public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(config);

        var shared = GetOrCreateHandler();
        registry.Register(PrivacyCurtainActionHandler.OffActionId, shared);
        registry.Register(PrivacyCurtainActionHandler.OnActionId, shared);
        registry.Register(PrivacyCurtainActionHandler.ToggleActionId, shared);

        TrayDiagnostics.Write("screen handlers registered: privacy-curtain");
    }

    public void Dispose()
    {
        PrivacyCurtainActionHandler? current;
        lock (gate)
        {
            current = handler;
            handler = null;
        }

        current?.Dispose();
    }

    private PrivacyCurtainActionHandler GetOrCreateHandler()
    {
        lock (gate)
        {
            return handler ??= new PrivacyCurtainActionHandler(surfaceFactory(), TrayDiagnostics.Write);
        }
    }
}
