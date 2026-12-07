using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Startup;

public sealed class UnavailableActionHandler : IActionHandler
{
    public string Mechanism => "not-implemented";

    public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return ValueTask.FromResult(ActionHandlerResult.Failed(
            $"Action '{context.ActionId}' is not available.",
            "No handler is registered for this action id in this session."));
    }
}
