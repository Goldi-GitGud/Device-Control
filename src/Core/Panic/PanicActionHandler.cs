using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Panic;

/// <summary>
/// Composite handler for <see cref="ConfigActionCatalog.PanicAll"/> that fans out each configured
/// device family's <c>.off</c> action in parallel under a bounded global timeout.
/// </summary>
public sealed class PanicActionHandler : IActionHandler
{
    /// <summary>Stable mechanism identifier reported in action outcomes and logs.</summary>
    public const string MechanismName = "panic-composite";

    /// <summary>Semantic action identifier handled by this orchestrator.</summary>
    public const string ActionId = ConfigActionCatalog.PanicAll;

    private static readonly TimeSpan CancellationSettleWindow = TimeSpan.FromMilliseconds(20);

    private readonly Func<ConfigPanic> _panicConfigProvider;
    private readonly Func<string, string, CancellationToken, Task<ActionResult>> _executeMemberAsync;
    private readonly TimeSpan _globalTimeout;

    /// <summary>
    /// Creates a panic-all orchestrator.
    /// </summary>
    /// <param name="panicConfigProvider">Reads the live <see cref="ConfigPanic"/> membership on each run.</param>
    /// <param name="executeMemberAsync">
    /// Executes one member <c>.off</c> action (<c>(memberActionId, trigger, cancellationToken)</c>),
    /// typically by dispatching it through <see cref="ActionDispatcher"/> on that family's own device key.
    /// </param>
    /// <param name="globalTimeout">
    /// Overall timeout budget for the parallel fan-out. Defaults to <see cref="ActionDispatcherOptions.PanicTimeout"/> (15 s).
    /// </param>
    public PanicActionHandler(
        Func<ConfigPanic> panicConfigProvider,
        Func<string, string, CancellationToken, Task<ActionResult>> executeMemberAsync,
        TimeSpan? globalTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(panicConfigProvider);
        ArgumentNullException.ThrowIfNull(executeMemberAsync);

        var resolvedTimeout = globalTimeout ?? new ActionDispatcherOptions().PanicTimeout;
        ValidateTimeout(resolvedTimeout);

        _panicConfigProvider = panicConfigProvider;
        _executeMemberAsync = executeMemberAsync;
        _globalTimeout = resolvedTimeout;
    }

    /// <inheritdoc />
    public string Mechanism => MechanismName;

    /// <inheritdoc />
    public async ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var memberActionIds = ResolveMemberActionIds();
        if (memberActionIds.Count == 0)
        {
            return ActionHandlerResult.Failed(
                message: "Panic-all membership is empty.",
                detail: "No device categories are configured in settings.panic.includes.");
        }

        using var timeoutCts = _globalTimeout == Timeout.InfiniteTimeSpan
            ? new CancellationTokenSource()
            : new CancellationTokenSource(_globalTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        var memberTasks = new Task<ActionItemResult>[memberActionIds.Count];
        for (var i = 0; i < memberActionIds.Count; i++)
        {
            var memberActionId = memberActionIds[i];
            memberTasks[i] = Task.Run(
                () => RunMemberAsync(memberActionId, context.Trigger, timeoutCts, cancellationToken, linkedCts.Token),
                CancellationToken.None);
        }

        var allTasks = Task.WhenAll(memberTasks);
        var timedOut = false;

        try
        {
            await allTasks.WaitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            timedOut = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            foreach (var memberTask in memberTasks)
            {
                ObserveTask(memberTask);
            }

            throw;
        }

        if (timedOut)
        {
            await SettleCancelledMembersAsync(memberTasks).ConfigureAwait(false);
        }

        var items = CollectItemResults(memberActionIds, memberTasks);
        return BuildAggregateResult(items, timedOut);
    }

    private IReadOnlyList<string> ResolveMemberActionIds()
    {
        var config = _panicConfigProvider();
        if (config?.Includes is not { Count: > 0 } includes)
        {
            return Array.Empty<string>();
        }

        var seen = new HashSet<ConfigPanicCategory>();
        var actionIds = new List<string>(includes.Count);

        foreach (var category in includes)
        {
            if (!seen.Add(category))
            {
                continue;
            }

            actionIds.Add(ConfigActionCatalog.OffActionId(category));
        }

        return actionIds;
    }

    private async Task<ActionItemResult> RunMemberAsync(
        string memberActionId,
        string trigger,
        CancellationTokenSource timeoutCts,
        CancellationToken callerToken,
        CancellationToken linkedToken)
    {
        try
        {
            var result = await _executeMemberAsync(memberActionId, trigger, linkedToken).ConfigureAwait(false);
            var panickedOnTimeout = timeoutCts.IsCancellationRequested && !callerToken.IsCancellationRequested;
            return MapMemberResult(memberActionId, result, panickedOnTimeout);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !callerToken.IsCancellationRequested)
        {
            return CreateTimeoutItem(memberActionId);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            return new ActionItemResult
            {
                ItemId = memberActionId,
                Status = ActionStatus.Failed,
                Message = $"{memberActionId} was cancelled.",
            };
        }
        catch (Exception ex)
        {
            return new ActionItemResult
            {
                ItemId = memberActionId,
                Status = ActionStatus.Failed,
                Message = $"{memberActionId} threw {ex.GetType().Name}.",
                Detail = $"{ex.GetType().Name}: {ex.Message}",
            };
        }
    }

    private ActionItemResult MapMemberResult(
        string memberActionId,
        ActionResult? result,
        bool panickedOnTimeout)
    {
        if (result is null)
        {
            return new ActionItemResult
            {
                ItemId = memberActionId,
                Status = ActionStatus.Failed,
                Message = $"{memberActionId} returned no result.",
                Detail = "The member executor returned null.",
            };
        }

        if (result.Failure is { } failure)
        {
            if (panickedOnTimeout && failure == ActionFailureKind.Cancelled)
            {
                return CreateTimeoutItem(memberActionId, result.Detail ?? result.Message);
            }

            return new ActionItemResult
            {
                ItemId = memberActionId,
                Status = ActionStatus.Failed,
                VerifiedState = result.VerifiedState,
                Message = ResolveFailureMessage(memberActionId, result),
                Detail = result.Detail ?? failure.ToString(),
            };
        }

        if (result.Status == ActionStatus.Ok)
        {
            if (string.IsNullOrWhiteSpace(result.VerifiedState))
            {
                return new ActionItemResult
                {
                    ItemId = memberActionId,
                    Status = ActionStatus.Failed,
                    Message = $"{memberActionId} reported Ok without a verified state.",
                    Detail = result.Detail ?? result.Message,
                };
            }

            return new ActionItemResult
            {
                ItemId = memberActionId,
                Status = ActionStatus.Ok,
                VerifiedState = result.VerifiedState,
                Message = result.Message,
                Detail = result.Detail,
            };
        }

        if (result.Status == ActionStatus.Partial)
        {
            return new ActionItemResult
            {
                ItemId = memberActionId,
                Status = ActionStatus.Partial,
                VerifiedState = result.VerifiedState,
                Message = result.Message ?? $"{memberActionId} completed partially.",
                Detail = result.Detail,
            };
        }

        return new ActionItemResult
        {
            ItemId = memberActionId,
            Status = ActionStatus.Failed,
            VerifiedState = result.VerifiedState,
            Message = ResolveFailureMessage(memberActionId, result),
            Detail = result.Detail,
        };
    }

    private static async Task SettleCancelledMembersAsync(Task<ActionItemResult>[] memberTasks)
    {
        var pending = memberTasks.Where(static t => !t.IsCompleted).ToArray();
        if (pending.Length == 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(pending).WaitAsync(CancellationSettleWindow).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Non-cooperative member ignored cancellation; collect honest timeout entries below.
        }
        catch
        {
            // Individual task exceptions are handled via task inspection/observation.
        }
    }

    private ActionItemResult[] CollectItemResults(
        IReadOnlyList<string> memberActionIds,
        Task<ActionItemResult>[] memberTasks)
    {
        var items = new ActionItemResult[memberActionIds.Count];
        for (var i = 0; i < memberTasks.Length; i++)
        {
            var task = memberTasks[i];
            if (task.IsCompletedSuccessfully)
            {
                items[i] = task.Result;
            }
            else if (task.IsFaulted)
            {
                var ex = task.Exception?.GetBaseException();
                items[i] = new ActionItemResult
                {
                    ItemId = memberActionIds[i],
                    Status = ActionStatus.Failed,
                    Message = ex is null
                        ? $"{memberActionIds[i]} failed unexpectedly."
                        : $"{memberActionIds[i]} threw {ex.GetType().Name}.",
                    Detail = ex is null ? null : $"{ex.GetType().Name}: {ex.Message}",
                };
            }
            else
            {
                ObserveTask(task);
                items[i] = CreateTimeoutItem(memberActionIds[i]);
            }
        }

        return items;
    }

    private ActionHandlerResult BuildAggregateResult(ActionItemResult[] items, bool timedOut)
    {
        var total = items.Length;
        var okCount = 0;
        var partialCount = 0;
        var failedCount = 0;
        List<string>? issueIds = null;

        foreach (var item in items)
        {
            switch (item.Status)
            {
                case ActionStatus.Ok:
                    okCount++;
                    break;
                case ActionStatus.Partial:
                    partialCount++;
                    (issueIds ??= new List<string>()).Add(item.ItemId);
                    break;
                default:
                    failedCount++;
                    (issueIds ??= new List<string>()).Add(item.ItemId);
                    break;
            }
        }

        var issueParts = new List<string>(2);
        if (partialCount > 0)
        {
            issueParts.Add($"{partialCount} partial");
        }

        if (failedCount > 0)
        {
            issueParts.Add($"{failedCount} failed");
        }

        var verifiedState = issueParts.Count == 0
            ? $"{okCount}/{total} off"
            : $"{okCount}/{total} off, {string.Join(", ", issueParts)}";

        string message;
        if (issueParts.Count == 0)
        {
            message = $"Panic cut verified: {okCount}/{total} off.";
        }
        else if (okCount == 0 && partialCount == 0)
        {
            message = timedOut
                ? $"Panic cut timed out after {FormatTimeout(_globalTimeout)}: 0/{total} off ({string.Join(", ", issueParts)})."
                : $"Panic cut failed: 0/{total} off ({string.Join(", ", issueParts)}).";
        }
        else
        {
            var issuesLabel = string.Join(", ", issueIds!);
            message = timedOut
                ? $"Panic cut timed out after {FormatTimeout(_globalTimeout)}: {okCount}/{total} off ({string.Join(", ", issueParts)}: {issuesLabel})."
                : $"Panic cut partial: {okCount}/{total} off ({string.Join(", ", issueParts)}: {issuesLabel}).";
        }

        var detail = string.Join("; ", items.Select(FormatItemDetail));
        return ActionHandlerResult.FromItems(verifiedState, items, message, detail);
    }

    private ActionItemResult CreateTimeoutItem(string memberActionId, string? detail = null) =>
        new()
        {
            ItemId = memberActionId,
            Status = ActionStatus.Failed,
            Message = $"Timed out after {FormatTimeout(_globalTimeout)}.",
            Detail = detail ?? $"Member '{memberActionId}' did not finish within the {FormatTimeout(_globalTimeout)} panic budget.",
        };

    private static string ResolveFailureMessage(string memberActionId, ActionResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.Message))
        {
            return result.Message;
        }

        return result.Failure is { } failure
            ? $"{memberActionId} failed ({failure})."
            : $"{memberActionId} failed.";
    }

    private static string FormatItemDetail(ActionItemResult item)
    {
        if (item.Status == ActionStatus.Ok)
        {
            return $"{item.ItemId}=ok ({item.VerifiedState})";
        }

        var summary = item.Message ?? item.VerifiedState ?? "failed";
        return $"{item.ItemId}={item.Status.ToString().ToLowerInvariant()} ({summary})";
    }

    private static string FormatTimeout(TimeSpan timeout) =>
        timeout.TotalSeconds >= 1
            ? $"{timeout.TotalSeconds:0.#}s"
            : $"{timeout.TotalMilliseconds:0}ms";

    private static void ValidateTimeout(TimeSpan globalTimeout)
    {
        if (globalTimeout == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        if (globalTimeout <= TimeSpan.Zero || globalTimeout > ActionDispatcher.MaximumTimeout)
        {
            throw new ArgumentOutOfRangeException(
                nameof(globalTimeout),
                globalTimeout,
                "Panic timeout must be positive (within timer limits) or Timeout.InfiniteTimeSpan.");
        }
    }

    private static void ObserveTask(Task task)
    {
        if (task.IsCompleted)
        {
            _ = task.Exception;
            return;
        }

        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
