using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Panic;

public sealed class ProfileActionHandler : IActionHandler
{
    public const string MechanismName = "profile-composite";

    private readonly ConfigProfile profile;
    private readonly CompositeActionExecutor executor;

    public ProfileActionHandler(
        ConfigProfile profile,
        Func<string, string, CancellationToken, Task<ActionResult>> executeMemberAsync,
        TimeSpan? globalTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(executeMemberAsync);

        this.profile = profile;
        var profileLabel = string.IsNullOrWhiteSpace(profile.Name) ? profile.Id : profile.Name;
        executor = new CompositeActionExecutor(
            label: $"Profile '{profileLabel}'",
            emptyMessage: $"Profile '{profileLabel}' membership is empty.",
            emptyDetail: "No targets are configured in this profile's includes list.",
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
        if (profile.Includes is not { Count: > 0 } includes)
        {
            return Array.Empty<string>();
        }

        var seen = new HashSet<ConfigProfileTarget>();
        var actionIds = new List<string>(includes.Count);

        foreach (var target in includes)
        {
            if (seen.Add(target))
            {
                actionIds.Add(ConfigActionCatalog.OffActionId(target));
            }
        }

        return actionIds;
    }
}
