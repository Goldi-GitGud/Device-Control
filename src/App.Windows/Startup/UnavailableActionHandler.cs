using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Startup;

/// <summary>
/// The honest placeholder for an action with no handler in this build. It never pretends
/// to have changed anything, and it is replaced automatically once a provider registers a
/// real handler for the same action id.
/// </summary>
public sealed class UnavailableActionHandler : IActionHandler
{
    /// <summary>The default build label reported to the user.</summary>
    public const string DefaultBuildLabel = "M3";

    private readonly string buildLabel;

    /// <summary>Creates the placeholder, optionally with a different build label.</summary>
    public UnavailableActionHandler(string buildLabel = DefaultBuildLabel)
    {
        this.buildLabel = string.IsNullOrWhiteSpace(buildLabel) ? DefaultBuildLabel : buildLabel;
    }

    /// <inheritdoc />
    public string Mechanism => "not-implemented";

    /// <inheritdoc />
    public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return ValueTask.FromResult(ActionHandlerResult.Failed(
            $"Action '{context.ActionId}' is not available in this build ({buildLabel}).",
            "No handler is registered for this action id in the current build."));
    }
}
