using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Panic;

public sealed class PanicActionHandler : IActionHandler
{
    public const string MechanismName = "panic-composite";

    public const string ActionId = ConfigActionCatalog.PanicAll;

    private readonly Func<ConfigPanic> panicConfigProvider;
    private readonly CompositeActionExecutor executor;

    public PanicActionHandler(
        Func<ConfigPanic> panicConfigProvider,
        Func<string, string, CancellationToken, Task<ActionResult>> executeMemberAsync,
        TimeSpan? globalTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(panicConfigProvider);
        ArgumentNullException.ThrowIfNull(executeMemberAsync);

        this.panicConfigProvider = panicConfigProvider;
        executor = new CompositeActionExecutor(
            label: "Lockdown",
            emptyMessage: "Panic-all membership is empty.",
            emptyDetail: "No device categories are configured in settings.panic.includes.",
            resolveMemberActionIds: ResolveMemberActionIds,
            executeMemberAsync: executeMemberAsync,
            globalTimeout: globalTimeout ?? new ActionDispatcherOptions().PanicTimeout);
    }

    public string Mechanism => MechanismName;

    public ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionContext context,
        CancellationToken cancellationToken) =>
        executor.ExecuteAsync(context, cancellationToken);

    private IReadOnlyList<string> ResolveMemberActionIds()
    {
        var config = panicConfigProvider();
        if (config?.Includes is not { Count: > 0 } includes)
        {
            return Array.Empty<string>();
        }

        var seen = new HashSet<ConfigPanicCategory>();
        var actionIds = new List<string>(includes.Count);

        foreach (var category in includes)
        {
            if (seen.Add(category))
            {
                actionIds.Add(ConfigActionCatalog.OffActionId(category));
            }
        }

        return actionIds;
    }
}
