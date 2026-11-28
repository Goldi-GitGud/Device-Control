using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Launch;

/// <summary>
/// Registers one <see cref="LaunchActionHandler"/> for every <c>launch</c> action in the
/// configuration. Discovery instantiates this provider at startup and again after every
/// successful reload, so launch actions need no wiring in <c>Program</c>.
/// </summary>
public sealed class LaunchActionHandlerProvider : IActionHandlerProvider
{
    /// <inheritdoc />
    public void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(config);

        var registered = 0;
        foreach (var action in config.Actions)
        {
            if (action.Type != ConfigActionType.Launch || string.IsNullOrWhiteSpace(action.Id))
            {
                continue;
            }

            registry.Register(action.Id, new LaunchActionHandler(action.Executable, action.Arguments));
            registered++;
        }

        if (registered > 0)
        {
            // Diagnostics only (M1-7 owns the structured log); this is the evidence that the
            // provider was discovered and registered for the loaded configuration.
            TrayDiagnostics.Write($"launch handlers registered: {registered}");
        }
    }
}
