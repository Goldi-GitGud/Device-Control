using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Mic;

public sealed class MicActionHandlerProvider : IActionHandlerProvider, IDisposable
{
    private readonly object gate = new();
    private MicActionHandler? handler;

    public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(config);

        var shared = GetOrCreateHandler();
        registry.Register(MicActionHandler.OffActionId, shared);
        registry.Register(MicActionHandler.OnActionId, shared);
        registry.Register(MicActionHandler.ToggleActionId, shared);

        TrayDiagnostics.Write("mic handlers registered: endpoint-mute");
    }

    public void Dispose()
    {
        MicActionHandler? current;
        lock (gate)
        {
            current = handler;
            handler = null;
        }

        current?.Dispose();
    }

    private MicActionHandler GetOrCreateHandler()
    {
        lock (gate)
        {
            return handler ??= new MicActionHandler(diagnostics: TrayDiagnostics.Write);
        }
    }
}
