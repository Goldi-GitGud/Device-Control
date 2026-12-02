namespace DeviceControl.Core.Actions;

public interface IActionHandler
{
    string Mechanism { get; }

    ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken);
}
