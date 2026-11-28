using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Mic;

/// <summary>
/// Registers the mic cut for the three built-in mic actions.
/// </summary>
/// <remarks>
/// <para>
/// The same handler instance serves <c>mic.off</c>, <c>mic.on</c>, and <c>mic.toggle</c> so the
/// off-state guard has exactly one owner and a toggle cannot race the guard's scan.
/// </para>
/// <para>
/// Device actions are not declared in the configuration's <c>actions</c> list; they are reachable
/// through hotkeys and panic. The provider therefore registers the mic ids unconditionally, and
/// the configuration argument is accepted only to satisfy the seam.
/// </para>
/// <para>
/// The provider survives configuration reloads (discovery constructs it once), so it caches the
/// handler instead of starting a new guard on every reload.
/// </para>
/// </remarks>
public sealed class MicActionHandlerProvider : IActionHandlerProvider, IDisposable
{
    private readonly object gate = new();
    private MicActionHandler? handler;

    /// <inheritdoc />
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

    /// <inheritdoc />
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
