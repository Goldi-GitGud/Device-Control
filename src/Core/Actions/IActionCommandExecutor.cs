using DeviceControl.Core.Actions;

namespace DeviceControl.Core.Actions;

public interface IActionCommandExecutor
{
    bool CanExecute(string actionId);

    ValueTask<ActionCommandOutcome> ExecuteAsync(
        ActionCommand command,
        CancellationToken cancellationToken);
}
