using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Startup;

public sealed class UnavailableActionHandler : IActionHandler
{
    public const string DefaultBuildLabel = "M3";

    private readonly string buildLabel;

    public UnavailableActionHandler(string buildLabel = DefaultBuildLabel)
    {
        this.buildLabel = string.IsNullOrWhiteSpace(buildLabel) ? DefaultBuildLabel : buildLabel;
    }

    public string Mechanism => "not-implemented";

    public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return ValueTask.FromResult(ActionHandlerResult.Failed(
            $"Action '{context.ActionId}' is not available in this build ({buildLabel}).",
            "No handler is registered for this action id in the current build."));
    }
}
