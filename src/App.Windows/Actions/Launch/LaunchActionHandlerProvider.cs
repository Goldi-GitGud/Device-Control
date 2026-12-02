using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Actions.Launch;

public sealed class LaunchActionHandlerProvider : IActionHandlerProvider
{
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
            TrayDiagnostics.Write($"launch handlers registered: {registered}");
        }
    }
}
