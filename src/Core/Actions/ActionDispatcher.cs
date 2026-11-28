namespace DeviceControl.Core.Actions;

/// <summary>
/// Queues action requests and executes them with a per-request timeout, cancellation,
/// repeat suppression, per-device serialization, and a completion callback.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="EnqueueAsync"/> records the debounce timestamp and hands the request to the thread
/// pool. It does not run the handler on the caller's thread, so a hotkey path can enqueue and
/// return without blocking.
/// </para>
/// <para>
/// The per-request budget starts when the request is accepted (that is, inside
/// <see cref="EnqueueAsync"/>), not when the device queue turn arrives. A request that spends its
/// whole budget waiting for the device queue is reported as
/// <see cref="ActionFailureKind.TimedOut"/> without invoking its handler.
/// <see cref="ActionResult.Duration"/> is always the acceptance-to-publication interval, so it
/// includes the queue wait.
/// </para>
/// <para>
/// The handler is invoked on a dedicated thread-pool task and the timeout covers that invocation,
/// including a handler that blocks synchronously before returning its <see cref="ValueTask{TResult}"/>
/// or one that ignores its cancellation token. A handler that outlives the budget is abandoned: it
/// keeps running, but its eventual result is discarded and never published.
/// </para>
/// <para>
/// Requests with the same <see cref="ActionRequest.DeviceKey"/> run one at a time in enqueue order.
/// Requests with different device keys are independent and may run in parallel. This also means
/// the same action id and target are never executed concurrently. The next same-device request is
/// released only when the previous handler has actually returned, so an abandoned (timed-out)
/// handler still owns the device until it finishes; a permanently hung handler blocks that device's
/// queue, and queued requests then time out on their own budget.
/// </para>
/// <para>
/// Every request that returns a result publishes exactly one completion event, including
/// timeouts, cancellations, and repeat-guard suppressions. A suppressed request never invokes the
/// handler and changes no state; the event carries
/// <see cref="ActionFailureKind.SuppressedByRepeatGuard"/> so notifications can ignore it.
/// </para>
/// </remarks>
public sealed class ActionDispatcher : IDisposable
{
    /// <summary>
    /// The largest budget the timer infrastructure can represent
    /// (<see cref="uint.MaxValue"/> - 1 milliseconds, about 49.7 days).
    /// </summary>
    internal static readonly TimeSpan MaximumTimeout = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private readonly ActionDispatcherOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, Task> _deviceTails = new(StringComparer.Ordinal);
    private readonly object _queueGate = new();
    private readonly Dictionary<ActionIdentity, long> _lastAcceptedByAction = new();
    private readonly object _debounceGate = new();
    private readonly List<IActionObserver> _observers = new();
    private readonly object _observerGate = new();
    private readonly CancellationTokenSource _shutdown = new();
    private int _disposed;

    /// <summary>
    /// Creates a dispatcher. <paramref name="timeProvider"/> defaults to <see cref="TimeProvider.System"/>;
    /// tests can inject a fake clock for debounce and duration.
    /// </summary>
    public ActionDispatcher(ActionDispatcherOptions? options = null, TimeProvider? timeProvider = null)
    {
        _options = options ?? new ActionDispatcherOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
        ValidateOptions(_options);
    }

    /// <summary>The limits and defaults used by this dispatcher.</summary>
    public ActionDispatcherOptions Options => _options;

    /// <summary>
    /// Raised once for every request that returns a result. Event subscriber exceptions are
    /// isolated and do not prevent the result from being returned.
    /// </summary>
    public event Action<ActionCompleted>? Completed;

    /// <summary>
    /// Registers a synchronous completion observer. Dispose the returned subscription to remove it.
    /// </summary>
    public IDisposable Subscribe(IActionObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);

        lock (_observerGate)
        {
            _observers.Add(observer);
        }

        return new ObserverSubscription(this, observer);
    }

    /// <summary>
    /// Enqueues an action request and returns its task. The call itself never waits for the handler.
    /// </summary>
    /// <param name="request">The action and target to execute.</param>
    /// <param name="cancellationToken">Cancels the request while queued or executing.</param>
    public Task<ActionResult> EnqueueAsync(ActionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateRequest(request);

        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(ActionDispatcher));
        }

        var mechanism = ReadMechanism(request.Handler);
        var timeout = NormalizeTimeout(
            request.Timeout ?? _options.TimeoutFor(request.Layer),
            nameof(ActionRequest.Timeout));

        long acceptedAt;
        var suppressed = false;
        lock (_debounceGate)
        {
            var now = _timeProvider.GetTimestamp();
            acceptedAt = now;

            var identity = new ActionIdentity(request.ActionId, request.DeviceKey);
            if (_options.RepeatGuardWindow > TimeSpan.Zero
                && _lastAcceptedByAction.TryGetValue(identity, out var lastAccepted)
                && _timeProvider.GetElapsedTime(lastAccepted, now) < _options.RepeatGuardWindow)
            {
                suppressed = true;
            }
            else
            {
                _lastAcceptedByAction[identity] = now;
            }
        }

        if (suppressed)
        {
            return Task.Run(() => CreateSuppressedResult(request, mechanism, acceptedAt));
        }

        // The budget starts at acceptance, so the device-queue wait is inside it.
        var timeoutCancellation = timeout is { } budget
            ? new CancellationTokenSource(budget, _timeProvider)
            : null;

        Task<ActionResult> queued;
        Task deviceTail;
        lock (_queueGate)
        {
            var previous = _deviceTails.TryGetValue(request.DeviceKey, out var tail)
                ? tail
                : Task.CompletedTask;

            var handlerCompletion = new TaskCompletionSource<object?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            queued = Task.Run(() => RunQueuedAsync(
                previous,
                handlerCompletion,
                request,
                timeoutCancellation,
                timeout,
                mechanism,
                acceptedAt,
                cancellationToken));

            // The next same-device request waits for the previous result to be published *and* for
            // the previous handler to actually return. The first half keeps publication order at
            // enqueue order; the second keeps an abandoned (timed-out) handler's overlap out (D2).
            deviceTail = Task.WhenAll(previous, handlerCompletion.Task, queued);
            _deviceTails[request.DeviceKey] = deviceTail;
        }

        _ = deviceTail.ContinueWith(
            _ => RemoveTail(request.DeviceKey, deviceTail),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return queued;
    }

    /// <summary>Cancels in-flight handlers through their cancellation tokens.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _shutdown.Cancel();
    }

    private async Task<ActionResult> RunQueuedAsync(
        Task previous,
        TaskCompletionSource<object?> handlerCompletion,
        ActionRequest request,
        CancellationTokenSource? timeoutCancellation,
        TimeSpan? timeout,
        string mechanism,
        long acceptedAt,
        CancellationToken callerToken)
    {
        Task<ActionHandlerResult>? handlerTask = null;
        try
        {
            using var queueCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                callerToken,
                _shutdown.Token,
                timeoutCancellation?.Token ?? CancellationToken.None);

            try
            {
                await previous.WaitAsync(queueCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (queueCancellation.IsCancellationRequested)
            {
                return AbortBeforeHandler(request, mechanism, acceptedAt, callerToken, timeoutCancellation, timeout);
            }
            catch
            {
                // A previous request failed unexpectedly; the per-device queue must continue.
            }

            // The budget may have expired exactly as the device turn arrived: do not invoke the
            // handler at all (D3).
            if (queueCancellation.IsCancellationRequested)
            {
                return AbortBeforeHandler(request, mechanism, acceptedAt, callerToken, timeoutCancellation, timeout);
            }

            return await DispatchAsync(
                request,
                timeoutCancellation,
                timeout,
                mechanism,
                acceptedAt,
                callerToken,
                started => handlerTask = started).ConfigureAwait(false);
        }
        finally
        {
            // Release the device only when the abandoned handler has actually returned (D2).
            var started = handlerTask;
            if (started is null)
            {
                handlerCompletion.TrySetResult(null);
            }
            else
            {
                _ = started.ContinueWith(
                    static (_, state) => ((TaskCompletionSource<object?>)state!).TrySetResult(null),
                    handlerCompletion,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            timeoutCancellation?.Dispose();
        }
    }

    private async Task<ActionResult> DispatchAsync(
        ActionRequest request,
        CancellationTokenSource? timeoutCancellation,
        TimeSpan? timeout,
        string mechanism,
        long started,
        CancellationToken callerToken,
        Action<Task<ActionHandlerResult>> onHandlerStarted)
    {
        using var executionCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            callerToken,
            _shutdown.Token,
            timeoutCancellation?.Token ?? CancellationToken.None);

        if (executionCancellation.IsCancellationRequested)
        {
            return AbortBeforeHandler(request, mechanism, started, callerToken, timeoutCancellation, timeout);
        }

        var context = new ActionContext
        {
            ActionId = request.ActionId,
            DeviceKey = request.DeviceKey,
            Layer = request.Layer,
            Trigger = request.Trigger,
        };

        // Invoke the handler on its own task so a synchronous block cannot delay the timeout, and
        // so the dispatcher can stop waiting without blocking the caller (D1).
        var handlerTask = Task.Run(
            () => InvokeHandlerAsync(request.Handler, context, executionCancellation.Token));
        onHandlerStarted(handlerTask);

        try
        {
            var handlerResult = await handlerTask
                .WaitAsync(executionCancellation.Token)
                .ConfigureAwait(false);

            if (handlerResult is null)
            {
                return CompleteFailure(
                    request,
                    mechanism,
                    started,
                    ActionFailureKind.ContractViolation,
                    "The action handler returned a null result.",
                    detail: "ExecuteAsync must return an ActionHandlerResult.");
            }

            return CompleteFromHandler(request, mechanism, started, handlerResult);
        }
        catch (OperationCanceledException) when (callerToken.IsCancellationRequested)
        {
            Observe(handlerTask);
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.Cancelled,
                "The action was cancelled by the caller.");
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            Observe(handlerTask);
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.Cancelled,
                "The dispatcher is shutting down.");
        }
        catch (OperationCanceledException) when (timeoutCancellation?.IsCancellationRequested == true)
        {
            // The handler may still be running. Its eventual result is discarded, not published.
            Observe(handlerTask);
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.TimedOut,
                $"The action timed out after {timeout}.");
        }
        catch (OperationCanceledException exception) when (!executionCancellation.IsCancellationRequested)
        {
            // The handler cancelled an internal operation (inner CTS, HttpClient timeout) while the
            // dispatcher's own token was never signalled: that is a handler error, not Cancelled (D9).
            Observe(handlerTask);
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.HandlerError,
                "The action handler was cancelled by an internal operation.",
                exception: exception);
        }
        catch (OperationCanceledException exception)
        {
            Observe(handlerTask);
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.Cancelled,
                "The action was cancelled.",
                exception: exception);
        }
        catch (Exception exception)
        {
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.HandlerError,
                "The action handler threw an exception.",
                exception: exception);
        }
    }

    private ActionResult AbortBeforeHandler(
        ActionRequest request,
        string mechanism,
        long started,
        CancellationToken callerToken,
        CancellationTokenSource? timeoutCancellation,
        TimeSpan? timeout)
    {
        if (callerToken.IsCancellationRequested)
        {
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.Cancelled,
                "The action was cancelled while waiting for the device queue.");
        }

        if (_shutdown.IsCancellationRequested)
        {
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.Cancelled,
                "The dispatcher is shutting down.");
        }

        if (timeoutCancellation?.IsCancellationRequested == true)
        {
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.TimedOut,
                $"The action timed out after {timeout}.");
        }

        return CompleteFailure(
            request,
            mechanism,
            started,
            ActionFailureKind.Cancelled,
            "The action was cancelled.");
    }

    private void RemoveTail(string deviceKey, Task completed)
    {
        lock (_queueGate)
        {
            if (_deviceTails.TryGetValue(deviceKey, out var current) && ReferenceEquals(current, completed))
            {
                _deviceTails.Remove(deviceKey);
            }
        }
    }

    private ActionResult CompleteFromHandler(
        ActionRequest request,
        string mechanism,
        long started,
        ActionHandlerResult handlerResult)
    {
        if (!Enum.IsDefined(handlerResult.Status))
        {
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.ContractViolation,
                "The action handler returned an unknown status.",
                detail: $"Unknown ActionStatus value: {(int)handlerResult.Status}.",
                handlerResult: handlerResult);
        }

        if (handlerResult.Status is (ActionStatus.Ok or ActionStatus.Partial)
            && string.IsNullOrWhiteSpace(handlerResult.VerifiedState))
        {
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.ContractViolation,
                $"The action handler reported {handlerResult.Status} without a verified state.",
                detail: "A successful or partial result must contain the state read back after the change.",
                handlerResult: handlerResult);
        }

        if (handlerResult.Status == ActionStatus.Partial
            && (handlerResult.Items is null || handlerResult.Items.Count == 0))
        {
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.ContractViolation,
                "The action handler reported Partial without per-item results.",
                detail: "A partial outcome must contain at least one ActionItemResult.",
                handlerResult: handlerResult);
        }

        if (FindItemViolation(handlerResult) is { } violation)
        {
            return CompleteFailure(
                request,
                mechanism,
                started,
                ActionFailureKind.ContractViolation,
                violation.Message,
                detail: violation.Detail,
                handlerResult: handlerResult);
        }

        return PublishAndCreate(
            request,
            mechanism,
            started,
            handlerResult.Status,
            handlerResult.VerifiedState,
            handlerResult.Message,
            handlerResult.Detail,
            handlerResult.Items ?? Array.Empty<ActionItemResult>(),
            failure: null);
    }

    private static (string Message, string Detail)? FindItemViolation(ActionHandlerResult handlerResult)
    {
        if (handlerResult.Items is null)
        {
            return null;
        }

        foreach (var item in handlerResult.Items)
        {
            if (item is null)
            {
                return (
                    "The action handler returned a null per-item result.",
                    "Items must not contain null entries.");
            }

            if (!Enum.IsDefined(item.Status))
            {
                return (
                    "The action handler returned a per-item result with an unknown status.",
                    $"Item '{item.ItemId}' has an unknown ActionStatus value: {(int)item.Status}.");
            }

            if (item.Status == ActionStatus.Ok && string.IsNullOrWhiteSpace(item.VerifiedState))
            {
                return (
                    "The action handler reported a per-item Ok without a verified state.",
                    $"Item '{item.ItemId}' must contain the state read back after the change.");
            }
        }

        return null;
    }

    private ActionResult CompleteFailure(
        ActionRequest request,
        string mechanism,
        long started,
        ActionFailureKind failure,
        string message,
        string? detail = null,
        Exception? exception = null,
        ActionHandlerResult? handlerResult = null)
    {
        var resolvedDetail = detail
            ?? (exception is null
                ? handlerResult?.Detail
                : $"{exception.GetType().Name}: {exception.Message}");

        return PublishAndCreate(
            request,
            mechanism,
            started,
            ActionStatus.Failed,
            handlerResult?.VerifiedState,
            message,
            resolvedDetail,
            handlerResult?.Items ?? Array.Empty<ActionItemResult>(),
            failure);
    }

    private ActionResult PublishAndCreate(
        ActionRequest request,
        string mechanism,
        long started,
        ActionStatus status,
        string? verifiedState,
        string? message,
        string? detail,
        IReadOnlyList<ActionItemResult> items,
        ActionFailureKind? failure,
        TimeSpan? durationOverride = null)
    {
        var duration = durationOverride ?? _timeProvider.GetElapsedTime(started);
        var timestamp = _timeProvider.GetUtcNow();

        var result = new ActionResult
        {
            ActionId = request.ActionId,
            DeviceKey = request.DeviceKey,
            Layer = request.Layer,
            Status = status,
            Mechanism = mechanism,
            Duration = duration,
            VerifiedState = verifiedState,
            Message = message,
            Detail = detail,
            Items = items,
            Failure = failure,
        };

        Publish(new ActionCompleted
        {
            Timestamp = timestamp,
            ActionId = request.ActionId,
            DeviceKey = request.DeviceKey,
            Trigger = request.Trigger,
            Layer = request.Layer,
            Duration = duration,
            Result = result,
        });

        return result;
    }

    private ActionResult CreateSuppressedResult(ActionRequest request, string mechanism, long started)
        => PublishAndCreate(
            request,
            mechanism,
            started,
            ActionStatus.Failed,
            verifiedState: null,
            message: "The request was suppressed by the repeat guard.",
            detail: $"Action '{request.ActionId}' on device '{request.DeviceKey}' was already accepted "
                + $"within the {_options.RepeatGuardWindow} repeat-guard window.",
            items: Array.Empty<ActionItemResult>(),
            failure: ActionFailureKind.SuppressedByRepeatGuard,
            durationOverride: TimeSpan.Zero);

    private void Publish(ActionCompleted completed)
    {
        var handlers = Completed;
        if (handlers is not null)
        {
            foreach (var callback in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<ActionCompleted>)callback)(completed);
                }
                catch
                {
                    // Observers must not be able to break dispatch.
                }
            }
        }

        IActionObserver[] observers;
        lock (_observerGate)
        {
            observers = _observers.ToArray();
        }

        foreach (var observer in observers)
        {
            try
            {
                observer.OnCompleted(completed);
            }
            catch
            {
                // Observers must not be able to break dispatch.
            }
        }
    }

    private static async Task<ActionHandlerResult> InvokeHandlerAsync(
        IActionHandler handler,
        ActionContext context,
        CancellationToken cancellationToken)
        => await handler.ExecuteAsync(context, cancellationToken).ConfigureAwait(false);

    private static void Observe(Task task)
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

    private static string ReadMechanism(IActionHandler handler)
    {
        try
        {
            var mechanism = handler.Mechanism;
            return string.IsNullOrWhiteSpace(mechanism) ? "unspecified" : mechanism;
        }
        catch
        {
            return "unspecified";
        }
    }

    private static void ValidateOptions(ActionDispatcherOptions options)
    {
        ValidateOptionTimeout(options.DefaultTimeout, nameof(ActionDispatcherOptions.DefaultTimeout));
        ValidateOptionTimeout(options.L2Timeout, nameof(ActionDispatcherOptions.L2Timeout));
        ValidateOptionTimeout(options.PanicTimeout, nameof(ActionDispatcherOptions.PanicTimeout));

        if (options.RepeatGuardWindow < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ActionDispatcherOptions.RepeatGuardWindow),
                options.RepeatGuardWindow,
                "RepeatGuardWindow must not be negative.");
        }
    }

    private static void ValidateOptionTimeout(TimeSpan timeout, string paramName)
    {
        if (timeout == Timeout.InfiniteTimeSpan)
        {
            return;
        }

        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                timeout,
                "The timeout must be positive or Timeout.InfiniteTimeSpan.");
        }

        if (timeout > MaximumTimeout)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                timeout,
                $"The timeout must not exceed {MaximumTimeout} (approximately 49.7 days).");
        }
    }

    /// <summary>
    /// Accepts <see cref="Timeout.InfiniteTimeSpan"/> (and an omitted value) as "no timeout" and
    /// rejects budgets above the cancellation-timer maximum before a dispatch starts (D5).
    /// </summary>
    private static TimeSpan? NormalizeTimeout(TimeSpan? timeout, string paramName)
    {
        if (timeout is not { } value)
        {
            return null;
        }

        if (value == Timeout.InfiniteTimeSpan)
        {
            return null;
        }

        if (value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                value,
                "Timeout must be positive or Timeout.InfiniteTimeSpan when specified.");
        }

        if (value > MaximumTimeout)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                value,
                $"Timeout must not exceed {MaximumTimeout} (approximately 49.7 days).");
        }

        return value;
    }

    private static void ValidateRequest(ActionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ActionId))
        {
            throw new ArgumentException("ActionId must not be empty.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.DeviceKey))
        {
            throw new ArgumentException("DeviceKey must not be empty.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.Trigger))
        {
            throw new ArgumentException("Trigger must not be empty.", nameof(request));
        }

        if (!Enum.IsDefined(request.Layer))
        {
            throw new ArgumentOutOfRangeException(
                nameof(ActionRequest.Layer),
                request.Layer,
                $"Layer must be a defined ActionLayer value: {(int)request.Layer} is unknown.");
        }

        if (request.Handler is null)
        {
            throw new ArgumentException("Handler must not be null.", nameof(request));
        }

        if (request.Timeout is { } timeout)
        {
            _ = NormalizeTimeout(timeout, nameof(ActionRequest.Timeout));
        }
    }

    /// <summary>Repeat-guard identity: the same action id on a different device is not a repeat.</summary>
    private readonly record struct ActionIdentity(string ActionId, string DeviceKey);

    private sealed class ObserverSubscription : IDisposable
    {
        private ActionDispatcher? _owner;
        private readonly IActionObserver _observer;

        public ObserverSubscription(ActionDispatcher owner, IActionObserver observer)
        {
            _owner = owner;
            _observer = observer;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            if (owner is null)
            {
                return;
            }

            lock (owner._observerGate)
            {
                owner._observers.Remove(_observer);
            }
        }
    }
}
