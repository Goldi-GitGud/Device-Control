using DeviceControl.Core.Models;

namespace DeviceControl.Core.Actions;

public interface IActionHandlerProvider
{
    void RegisterHandlers(ActionHandlerRegistry registry, ConfigDocument config);
}
