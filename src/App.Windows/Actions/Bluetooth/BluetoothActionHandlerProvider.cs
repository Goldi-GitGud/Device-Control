using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Bluetooth;

/// <summary>
/// Registers the radio cut for the three built-in Bluetooth actions.
/// </summary>
/// <remarks>
/// <para>
/// The same handler instance serves <c>bluetooth.off</c>, <c>bluetooth.on</c>, and
/// <c>bluetooth.toggle</c>; its gate serializes them so a toggle cannot interleave with the
/// explicit action that preceded it.
/// </para>
/// <para>
/// Device actions are not declared in the configuration's <c>actions</c> list; they are reachable
/// through hotkeys and panic. The provider therefore registers the ids unconditionally, and the
/// configuration argument is accepted only to satisfy the seam.
/// </para>
/// <para>
/// The provider survives configuration reloads (discovery constructs it once), so it caches the
/// handler and disposes it with the provider.
/// </para>
/// </remarks>
public sealed class BluetoothActionHandlerProvider : IActionHandlerProvider, IDisposable
{
    private readonly object gate = new();
    private BluetoothActionHandler? handler;

    /// <inheritdoc />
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

    /// <inheritdoc />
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
