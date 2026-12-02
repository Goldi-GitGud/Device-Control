using DeviceControl.Core.Actions;

namespace DeviceControl.Service.Windows.Actions;

public interface IActionCommandExecutor
{
    bool CanExecute(string actionId);

    ValueTask<ActionCommandOutcome> ExecuteAsync(
        ActionCommand command,
        CancellationToken cancellationToken);
}
