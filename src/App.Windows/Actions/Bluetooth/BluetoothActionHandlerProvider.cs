using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Bluetooth;

public sealed class BluetoothActionHandlerProvider : IActionHandlerProvider, IDisposable
{
    private readonly object gate = new();
    private BluetoothActionHandler? handler;

    public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(config);

        var shared = GetOrCreateHandler();
        registry.Register(BluetoothActionHandler.OffActionId, shared);
        registry.Register(BluetoothActionHandler.OnActionId, shared);
        registry.Register(BluetoothActionHandler.ToggleActionId, shared);

        TrayDiagnostics.Write("bluetooth handlers registered: radio-state");
    }

    public void Dispose()
    {
        BluetoothActionHandler? current;
        lock (gate)
        {
            current = handler;
            handler = null;
        }

        current?.Dispose();
    }

    private BluetoothActionHandler GetOrCreateHandler()
    {
        lock (gate)
        {
            return handler ??= new BluetoothActionHandler(diagnostics: TrayDiagnostics.Write);
        }
    }
}
