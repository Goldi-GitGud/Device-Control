using System.Collections.Concurrent;
using DeviceControl.Core.Actions;
using Xunit;

namespace DeviceControl.Core.Tests.Actions;

public sealed class ActionDispatcherTests
{
    [Fact]
    public async Task Success_ReturnsVerifiedStateAndPublishesEveryOutcome()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler("device-disable", (_, _) =>
        {
            time.Advance(TimeSpan.FromMilliseconds(250));
            return ValueTask.FromResult(
                ActionHandlerResult.Ok("off", "Camera disabled", "readback: Status=Error"));
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        var observer = new RecordingObserver();
        dispatcher.Completed += events.Enqueue;
        using var subscription = dispatcher.Subscribe(observer);

        var result = await dispatcher.EnqueueAsync(Request(handler));

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("mic.off", result.ActionId);
        Assert.Equal("audio-capture", result.DeviceKey);
        Assert.Equal(ActionLayer.L2Device, result.Layer);
        Assert.Equal("device-disable", result.Mechanism);
        Assert.Equal("off", result.VerifiedState);
        Assert.Equal("Camera disabled", result.Message);
        Assert.Equal("readback: Status=Error", result.Detail);
        Assert.Null(result.Failure);
        Assert.Empty(result.Items);
        Assert.Equal(TimeSpan.FromMilliseconds(250), result.Duration);

        var completed = Assert.Single(events);
        Assert.Same(result, completed.Result);
        Assert.Equal("mic.off", completed.ActionId);
        Assert.Equal("hotkey", completed.Trigger);
        Assert.Equal(ActionLayer.L2Device, completed.Layer);
        Assert.Equal(TimeSpan.FromMilliseconds(250), completed.Duration);
        Assert.Equal(time.GetUtcNow(), completed.Timestamp);

        var observed = Assert.Single(observer.Items);
        Assert.Same(result, observed.Result);

        var context = handler.LastContext
            ?? throw new InvalidOperationException("handler did not receive a context");
        Assert.Equal("mic.off", context.ActionId);
        Assert.Equal("audio-capture", context.DeviceKey);
        Assert.Equal("hotkey", context.Trigger);
    }

    [Fact]
    public async Task Timeout_ReportsTimedOutAndPublishesFailure()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler("device-disable", async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return ActionHandlerResult.Ok("unreachable");
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var task = dispatcher.EnqueueAsync(Request(handler, timeout: TimeSpan.FromSeconds(2)));
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        time.Advance(TimeSpan.FromSeconds(2));

        var result = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.TimedOut, result.Failure);
        Assert.Null(result.VerifiedState);
        Assert.True(result.Duration >= TimeSpan.FromSeconds(2));

        var completed = Assert.Single(events);
        Assert.Equal(ActionFailureKind.TimedOut, completed.Result.Failure);
        Assert.Equal(ActionStatus.Failed, completed.Result.Status);
        Assert.Equal("device-disable", completed.Result.Mechanism);
    }

    [Fact]
    public async Task L2TimeoutDefault_IsAppliedWhenRequestDoesNotOverride()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler("device-disable", async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return ActionHandlerResult.Ok("unreachable");
        });

        using var dispatcher = new ActionDispatcher(
            new ActionDispatcherOptions { L2Timeout = TimeSpan.FromSeconds(1) },
            time);

        var task = dispatcher.EnqueueAsync(Request(handler));
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        time.Advance(TimeSpan.FromSeconds(1));

        var result = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.TimedOut, result.Failure);
    }

    [Fact]
    public async Task CallerCancellation_ReportsCancelled()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler("device-disable", async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return ActionHandlerResult.Ok("unreachable");
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;
        using var cancellation = new CancellationTokenSource();

        var task = dispatcher.EnqueueAsync(Request(handler), cancellation.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        var result = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.Cancelled, result.Failure);
        Assert.Null(result.VerifiedState);

        var completed = Assert.Single(events);
        Assert.Equal(ActionFailureKind.Cancelled, completed.Result.Failure);
    }

    [Fact]
    public async Task RepeatedInvocationInsideDebounceWindow_IsSuppressedWithoutInvokingHandler()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler(
            "endpoint-mute",
            (_, _) => ValueTask.FromResult(ActionHandlerResult.Ok("muted")));

        using var dispatcher = new ActionDispatcher(
            new ActionDispatcherOptions { RepeatGuardWindow = TimeSpan.FromMilliseconds(300) },
            time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var request = Request(handler, actionId: "mic.off", layer: ActionLayer.L1OperatingSystem);

        var first = await dispatcher.EnqueueAsync(request);
        Assert.Equal(ActionStatus.Ok, first.Status);
        Assert.Single(events);

        var second = await dispatcher.EnqueueAsync(request);
        Assert.Equal(ActionStatus.Failed, second.Status);
        Assert.Equal(ActionFailureKind.SuppressedByRepeatGuard, second.Failure);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(2, events.Count);
        Assert.Equal(ActionFailureKind.SuppressedByRepeatGuard, events.Last().Result.Failure);
        Assert.Equal(TimeSpan.Zero, events.Last().Result.Duration);

        time.Advance(TimeSpan.FromMilliseconds(299));
        var third = await dispatcher.EnqueueAsync(request);
        Assert.Equal(ActionFailureKind.SuppressedByRepeatGuard, third.Failure);
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(3, events.Count);

        time.Advance(TimeSpan.FromMilliseconds(1));
        var fourth = await dispatcher.EnqueueAsync(request);
        Assert.Equal(ActionStatus.Ok, fourth.Status);
        Assert.Equal(2, handler.CallCount);
        Assert.Equal(4, events.Count);

        var otherAction = await dispatcher.EnqueueAsync(request with { ActionId = "mic.on" });
        Assert.Equal(ActionStatus.Ok, otherAction.Status);
        Assert.Equal(3, handler.CallCount);
        Assert.Equal(5, events.Count);
    }

    [Theory]
    [InlineData("camera.off", "camera.on", false)]
    [InlineData("camera.off", "camera.off", true)]
    public async Task RequestsForSameDevice_RunOneAtATime(
        string firstActionId,
        string secondActionId,
        bool advancePastDebounce)
    {
        var time = new ManualTimeProvider();
        var sync = new object();
        var active = 0;
        var maxActive = 0;
        var executions = 0;
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new FakeActionHandler("device-disable", async (_, _) =>
        {
            var execution = Interlocked.Increment(ref executions);
            lock (sync)
            {
                active++;
                if (active > maxActive)
                {
                    maxActive = active;
                }
            }

            try
            {
                if (execution == 1)
                {
                    firstStarted.TrySetResult();
                    await release.Task;
                }
            }
            finally
            {
                lock (sync)
                {
                    active--;
                }
            }

            return ActionHandlerResult.Ok("done");
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);

        var first = dispatcher.EnqueueAsync(
            Request(handler, actionId: firstActionId, deviceKey: "camera-0"));
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        if (advancePastDebounce)
        {
            time.Advance(TimeSpan.FromMilliseconds(400));
        }

        var second = dispatcher.EnqueueAsync(
            Request(handler, actionId: secondActionId, deviceKey: "camera-0"));

        release.TrySetResult();
        var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(results, result => Assert.Equal(ActionStatus.Ok, result.Status));
        Assert.Equal(2, handler.CallCount);
        lock (sync)
        {
            Assert.Equal(1, maxActive);
        }
    }

    [Fact]
    public async Task SameDeviceRequests_ExecuteInEnqueueOrder()
    {
        var time = new ManualTimeProvider();
        var order = new ConcurrentQueue<string>();
        var handler = new FakeActionHandler("device-disable", (context, _) =>
        {
            order.Enqueue(context.ActionId);
            return ValueTask.FromResult(ActionHandlerResult.Ok("done"));
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);

        var first = dispatcher.EnqueueAsync(
            Request(handler, actionId: "camera.off", deviceKey: "camera-0"));
        var second = dispatcher.EnqueueAsync(
            Request(handler, actionId: "camera.on", deviceKey: "camera-0"));

        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new[] { "camera.off", "camera.on" }, order);
    }

    [Fact]
    public async Task RequestsForDifferentDevices_RunInParallel()
    {
        var time = new ManualTimeProvider();
        var sync = new object();
        var active = 0;
        var maxActive = 0;
        var startedCount = 0;
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new FakeActionHandler("device-disable", async (_, _) =>
        {
            lock (sync)
            {
                active++;
                if (active > maxActive)
                {
                    maxActive = active;
                }
            }

            try
            {
                if (Interlocked.Increment(ref startedCount) == 2)
                {
                    bothStarted.TrySetResult();
                }

                await release.Task;
            }
            finally
            {
                lock (sync)
                {
                    active--;
                }
            }

            return ActionHandlerResult.Ok("done");
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);

        var first = dispatcher.EnqueueAsync(
            Request(handler, actionId: "camera.off", deviceKey: "device-1"));
        var second = dispatcher.EnqueueAsync(
            Request(handler, actionId: "wifi.off", deviceKey: "device-2"));

        await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        release.TrySetResult();

        var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(results, result => Assert.Equal(ActionStatus.Ok, result.Status));
        Assert.Equal(2, handler.CallCount);
        lock (sync)
        {
            Assert.Equal(2, maxActive);
        }
    }

    [Fact]
    public async Task PartialFailure_IsAggregatedWithPerItemResults()
    {
        var time = new ManualTimeProvider();
        var items = new[]
        {
            Item("mic-1", ActionStatus.Ok, "muted"),
            Item("mic-2", ActionStatus.Failed, "unmuted", "access denied"),
        };

        var handler = new FakeActionHandler(
            "endpoint-mute",
            (_, _) => ValueTask.FromResult(
                ActionHandlerResult.FromItems("1 of 2 endpoints muted", items, "Partial mute")));

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var result = await dispatcher.EnqueueAsync(
            Request(handler, actionId: "mic.off", layer: ActionLayer.L1OperatingSystem));

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.Equal("1 of 2 endpoints muted", result.VerifiedState);
        Assert.Equal("Partial mute", result.Message);
        Assert.Null(result.Failure);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(ActionStatus.Ok, result.Items[0].Status);
        Assert.Equal("muted", result.Items[0].VerifiedState);
        Assert.Equal(ActionStatus.Failed, result.Items[1].Status);
        Assert.Equal("unmuted", result.Items[1].VerifiedState);
        Assert.Equal("access denied", result.Items[1].Message);

        var completed = Assert.Single(events);
        Assert.Equal(ActionStatus.Partial, completed.Result.Status);
        Assert.Equal(2, completed.Result.Items.Count);
    }

    [Fact]
    public void FromItems_AggregatesOverallStatus()
    {
        var ok = Item("a", ActionStatus.Ok, "on");
        var failed = Item("b", ActionStatus.Failed, "off");

        Assert.Equal(
            ActionStatus.Ok,
            ActionHandlerResult.FromItems("all on", new[] { ok }).Status);

        Assert.Equal(
            ActionStatus.Failed,
            ActionHandlerResult.FromItems("all off", new[] { failed }).Status);

        Assert.Equal(
            ActionStatus.Partial,
            ActionHandlerResult.FromItems("mixed", new[] { ok, failed }).Status);
    }

    [Fact]
    public async Task OkWithoutVerifiedState_IsContractViolation()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler(
            "device-disable",
            (_, _) => ValueTask.FromResult(new ActionHandlerResult
            {
                Status = ActionStatus.Ok,
                VerifiedState = null,
            }));

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var result = await dispatcher.EnqueueAsync(Request(handler));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.ContractViolation, result.Failure);
        Assert.Null(result.VerifiedState);
        Assert.Single(events);
    }

    [Fact]
    public async Task PartialWithoutItems_IsContractViolation()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler(
            "endpoint-mute",
            (_, _) => ValueTask.FromResult(new ActionHandlerResult
            {
                Status = ActionStatus.Partial,
                VerifiedState = "partial",
            }));

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);

        var result = await dispatcher.EnqueueAsync(Request(handler));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.ContractViolation, result.Failure);
    }

    [Fact]
    public async Task HandlerException_IsReportedAsHandlerError()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler(
            "device-disable",
            (_, _) => throw new InvalidOperationException("boom"));

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var result = await dispatcher.EnqueueAsync(Request(handler));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.HandlerError, result.Failure);
        Assert.Contains("InvalidOperationException", result.Detail ?? string.Empty);
        Assert.Contains("boom", result.Detail ?? string.Empty);
        Assert.Single(events);
    }

    [Fact]
    public async Task ThrowingObservers_DoNotHideOutcomeFromOtherObservers()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler(
            "device-disable",
            (_, _) => ValueTask.FromResult(ActionHandlerResult.Ok("off")));

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        dispatcher.Completed += _ => throw new InvalidOperationException("event failure");

        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        using var throwingSubscription = dispatcher.Subscribe(new ThrowingObserver());
        var recorder = new RecordingObserver();
        using var recordingSubscription = dispatcher.Subscribe(recorder);

        var result = await dispatcher.EnqueueAsync(Request(handler));

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Single(events);
        Assert.Single(recorder.Items);
    }

    [Fact]
    public void Defaults_MatchPlanLimits()
    {
        var options = new ActionDispatcherOptions();

        Assert.Equal(TimeSpan.FromSeconds(10), options.L2Timeout);
        Assert.Equal(TimeSpan.FromSeconds(15), options.PanicTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(300), options.RepeatGuardWindow);
        Assert.Equal(options.L2Timeout, options.TimeoutFor(ActionLayer.L2Device));
        Assert.Equal(options.DefaultTimeout, options.TimeoutFor(ActionLayer.L1OperatingSystem));
        Assert.Equal(options.DefaultTimeout, options.TimeoutFor(ActionLayer.UserSession));
    }

    [Fact]
    public async Task BlockingHandler_IsReportedTimedOutWithoutWaitingForIt()
    {
        var time = new ManualTimeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim(false);
        var handler = new FakeActionHandler("device-disable", (_, _) =>
        {
            started.TrySetResult();
            gate.Wait(TimeSpan.FromSeconds(5));
            finished.TrySetResult();
            return ValueTask.FromResult(ActionHandlerResult.Ok("late"));
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var task = dispatcher.EnqueueAsync(Request(handler, timeout: TimeSpan.FromMilliseconds(100)));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        time.Advance(TimeSpan.FromMilliseconds(100));
        var result = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.TimedOut, result.Failure);
        Assert.Equal(1, handler.CallCount);

        var completed = Assert.Single(events);
        Assert.Equal(ActionFailureKind.TimedOut, completed.Result.Failure);

        // The synchronous block outlives the timeout; its late Ok must never be published.
        gate.Set();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(25);
        completed = Assert.Single(events);
        Assert.Equal(ActionFailureKind.TimedOut, completed.Result.Failure);
    }

    [Fact]
    public async Task LateHandlerResult_IsDiscardedAndNeverPublished()
    {
        var time = new ManualTimeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new ManualResetEventSlim(false);
        var handler = new FakeActionHandler("device-disable", (_, _) =>
        {
            started.TrySetResult();
            gate.Wait(TimeSpan.FromSeconds(5));
            finished.TrySetResult();
            return ValueTask.FromResult(ActionHandlerResult.Ok("late"));
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var task = dispatcher.EnqueueAsync(Request(handler, timeout: TimeSpan.FromMilliseconds(100)));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        time.Advance(TimeSpan.FromMilliseconds(100));
        var result = await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ActionFailureKind.TimedOut, result.Failure);

        gate.Set();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(25);

        var completed = Assert.Single(events);
        Assert.Equal(ActionFailureKind.TimedOut, completed.Result.Failure);
        Assert.Equal(ActionStatus.Failed, completed.Result.Status);
    }

    [Fact]
    public async Task TimedOutHandler_BlocksSameDeviceQueueUntilItReturns()
    {
        var time = new ManualTimeProvider();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // A token-ignoring handler that blocks its thread: pins D1 and D2 together.
        var first = new FakeActionHandler("device-disable", (_, _) =>
        {
            firstStarted.TrySetResult();
            release.Task.GetAwaiter().GetResult();
            return ValueTask.FromResult(ActionHandlerResult.Ok("late"));
        });

        var second = new FakeActionHandler("device-disable", (_, _) =>
        {
            secondStarted.TrySetResult();
            return ValueTask.FromResult(ActionHandlerResult.Ok("done"));
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var firstTask = dispatcher.EnqueueAsync(Request(
            first,
            actionId: "camera.off",
            deviceKey: "camera-0",
            timeout: TimeSpan.FromMilliseconds(100)));

        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        time.Advance(TimeSpan.FromMilliseconds(100));

        var firstResult = await firstTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ActionFailureKind.TimedOut, firstResult.Failure);

        var secondTask = dispatcher.EnqueueAsync(Request(
            second,
            actionId: "camera.on",
            deviceKey: "camera-0",
            timeout: Timeout.InfiniteTimeSpan));

        // The abandoned handler still owns the device, so the queued request must not start.
        await Task.Delay(200);
        Assert.False(secondStarted.Task.IsCompleted);
        Assert.False(secondTask.IsCompleted);
        Assert.Equal(0, second.CallCount);

        release.TrySetResult();

        var secondResult = await secondTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ActionStatus.Ok, secondResult.Status);
        Assert.Equal(1, second.CallCount);
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public async Task QueueWaitExpiry_TimesOutWithoutInvokingHandler()
    {
        var time = new ManualTimeProvider();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var occupierStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var occupier = new FakeActionHandler("device-disable", async (_, _) =>
        {
            occupierStarted.TrySetResult();
            await release.Task.ConfigureAwait(false);
            return ActionHandlerResult.Ok("done");
        });

        var queuedHandler = new FakeActionHandler(
            "device-disable",
            (_, _) => ValueTask.FromResult(ActionHandlerResult.Ok("never runs")));

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var occupierTask = dispatcher.EnqueueAsync(Request(
            occupier,
            actionId: "camera.off",
            deviceKey: "camera-0",
            timeout: Timeout.InfiniteTimeSpan));

        await occupierStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // The second request's budget starts at enqueue time, not when the device turn arrives.
        var queuedTask = dispatcher.EnqueueAsync(Request(
            queuedHandler,
            actionId: "camera.on",
            deviceKey: "camera-0",
            timeout: TimeSpan.FromMilliseconds(100)));

        time.Advance(TimeSpan.FromMilliseconds(100));

        var queuedResult = await queuedTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ActionStatus.Failed, queuedResult.Status);
        Assert.Equal(ActionFailureKind.TimedOut, queuedResult.Failure);
        Assert.Equal(0, queuedHandler.CallCount);
        Assert.InRange(
            queuedResult.Duration,
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMilliseconds(200));

        release.TrySetResult();
        var occupierResult = await occupierTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ActionStatus.Ok, occupierResult.Status);
        Assert.Equal(2, events.Count);
    }

    [Fact]
    public async Task RepeatGuard_IsKeyedByActionIdAndDeviceKey()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler(
            "endpoint-mute",
            (_, _) => ValueTask.FromResult(ActionHandlerResult.Ok("muted")));

        using var dispatcher = new ActionDispatcher(
            new ActionDispatcherOptions { RepeatGuardWindow = TimeSpan.FromMilliseconds(300) },
            time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var first = await dispatcher.EnqueueAsync(Request(
            handler,
            actionId: "mic.off",
            deviceKey: "device-1",
            layer: ActionLayer.L1OperatingSystem));
        var secondDevice = await dispatcher.EnqueueAsync(Request(
            handler,
            actionId: "mic.off",
            deviceKey: "device-2",
            layer: ActionLayer.L1OperatingSystem));

        Assert.Equal(ActionStatus.Ok, first.Status);
        Assert.Equal(ActionStatus.Ok, secondDevice.Status);
        Assert.Equal(2, handler.CallCount);

        var repeat = await dispatcher.EnqueueAsync(Request(
            handler,
            actionId: "mic.off",
            deviceKey: "device-1",
            layer: ActionLayer.L1OperatingSystem));

        Assert.Equal(ActionStatus.Failed, repeat.Status);
        Assert.Equal(ActionFailureKind.SuppressedByRepeatGuard, repeat.Failure);
        Assert.Equal(2, handler.CallCount);
        Assert.Equal(3, events.Count);
    }

    [Fact]
    public async Task InfiniteTimeout_NeverFires()
    {
        var time = new ManualTimeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeActionHandler("device-disable", async (_, _) =>
        {
            started.TrySetResult();
            await release.Task.ConfigureAwait(false);
            return ActionHandlerResult.Ok("done");
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);

        var task = dispatcher.EnqueueAsync(Request(handler, timeout: Timeout.InfiniteTimeSpan));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        time.Advance(TimeSpan.FromDays(365));
        Assert.False(task.IsCompleted);

        release.TrySetResult();
        var result = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Null(result.Failure);
        Assert.Equal(TimeSpan.FromDays(365), result.Duration);
    }

    [Fact]
    public async Task InfiniteDefaultTimeout_IsAccepted()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler(
            "device-disable",
            (_, _) => ValueTask.FromResult(ActionHandlerResult.Ok("off")));

        using var dispatcher = new ActionDispatcher(
            new ActionDispatcherOptions
            {
                DefaultTimeout = Timeout.InfiniteTimeSpan,
                L2Timeout = Timeout.InfiniteTimeSpan,
            },
            time);

        var result = await dispatcher.EnqueueAsync(Request(handler));
        Assert.Equal(ActionStatus.Ok, result.Status);
    }

    [Fact]
    public void TimeoutAboveMaximum_IsRejectedByValidation()
    {
        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), new ManualTimeProvider());
        var handler = new FakeActionHandler(
            "device-disable",
            (_, _) => ValueTask.FromResult(ActionHandlerResult.Ok("off")));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = dispatcher.EnqueueAsync(
                Request(handler, timeout: TimeSpan.FromMilliseconds((double)uint.MaxValue)));
        });

        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public void OptionsTimeoutAboveMaximum_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ActionDispatcher(
            new ActionDispatcherOptions { L2Timeout = TimeSpan.FromDays(60) },
            new ManualTimeProvider()));
    }

    [Fact]
    public async Task PartialWithBlankVerifiedState_IsContractViolation()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler("endpoint-mute", (_, _) => ValueTask.FromResult(
            new ActionHandlerResult
            {
                Status = ActionStatus.Partial,
                VerifiedState = "   ",
                Items = new[] { Item("mic-1", ActionStatus.Ok, "muted") },
            }));

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var result = await dispatcher.EnqueueAsync(Request(handler));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.ContractViolation, result.Failure);
        Assert.Single(events);
    }

    [Fact]
    public async Task ItemWithUndefinedStatus_IsContractViolation()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler("endpoint-mute", (_, _) => ValueTask.FromResult(
            new ActionHandlerResult
            {
                Status = ActionStatus.Ok,
                VerifiedState = "all muted",
                Items = new[] { Item("mic-1", (ActionStatus)99, "muted") },
            }));

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);

        var result = await dispatcher.EnqueueAsync(Request(handler));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.ContractViolation, result.Failure);
        Assert.Contains("99", result.Detail ?? string.Empty);
    }

    [Fact]
    public async Task ItemOkWithoutVerifiedState_IsContractViolation()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler("endpoint-mute", (_, _) => ValueTask.FromResult(
            new ActionHandlerResult
            {
                Status = ActionStatus.Ok,
                VerifiedState = "all muted",
                Items = new[] { Item("mic-1", ActionStatus.Ok) },
            }));

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);

        var result = await dispatcher.EnqueueAsync(Request(handler));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.ContractViolation, result.Failure);
        Assert.Contains("mic-1", result.Detail ?? string.Empty);
    }

    [Fact]
    public async Task OkWithItems_PropagatesItems()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler("endpoint-mute", (_, _) => ValueTask.FromResult(
            new ActionHandlerResult
            {
                Status = ActionStatus.Ok,
                VerifiedState = "all muted",
                Items = new[] { Item("mic-1", ActionStatus.Ok, "muted") },
            }));

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);

        var result = await dispatcher.EnqueueAsync(Request(handler));

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Null(result.Failure);
        var item = Assert.Single(result.Items);
        Assert.Equal("mic-1", item.ItemId);
        Assert.Equal("muted", item.VerifiedState);
    }

    [Fact]
    public async Task HandlerOperationCanceledException_IsHandlerError()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler(
            "device-disable",
            (_, _) => throw new OperationCanceledException("inner timeout"));

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var result = await dispatcher.EnqueueAsync(Request(handler));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.HandlerError, result.Failure);
        Assert.Contains("OperationCanceledException", result.Detail ?? string.Empty);
        Assert.Contains("inner timeout", result.Detail ?? string.Empty);
        Assert.Single(events);
    }

    [Fact]
    public async Task DispatcherDisposeDuringHandler_ReportsCancelled()
    {
        var time = new ManualTimeProvider();
        var handler = new FakeActionHandler("device-disable", async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return ActionHandlerResult.Ok("unreachable");
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);

        var task = dispatcher.EnqueueAsync(Request(handler));
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        dispatcher.Dispose();

        var result = await task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(ActionFailureKind.Cancelled, result.Failure);
    }

    [Fact]
    public void UndefinedLayer_IsRejected()
    {
        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), new ManualTimeProvider());
        var handler = new FakeActionHandler(
            "device-disable",
            (_, _) => ValueTask.FromResult(ActionHandlerResult.Ok("off")));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = dispatcher.EnqueueAsync(Request(handler, layer: (ActionLayer)42));
        });

        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task ConcurrentEnqueuesOnSameDevice_PublishInEnqueueOrder()
    {
        var time = new ManualTimeProvider();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new ConcurrentQueue<string>();

        var handler = new FakeActionHandler("device-disable", async (context, _) =>
        {
            order.Enqueue(context.ActionId);
            if (context.ActionId == "camera.off")
            {
                firstStarted.TrySetResult();
                await release.Task.ConfigureAwait(false);
            }

            return ActionHandlerResult.Ok("done");
        });

        using var dispatcher = new ActionDispatcher(
            new ActionDispatcherOptions { RepeatGuardWindow = TimeSpan.Zero },
            time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var firstTask = Task.Run(() => dispatcher.EnqueueAsync(Request(
            handler,
            actionId: "camera.off",
            deviceKey: "camera-0",
            timeout: Timeout.InfiniteTimeSpan)));

        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // The second thread races the still-running first request on the same device key.
        var secondTask = Task.Run(() => dispatcher.EnqueueAsync(Request(
            handler,
            actionId: "camera.on",
            deviceKey: "camera-0",
            timeout: Timeout.InfiniteTimeSpan)));

        await Task.Delay(100);
        Assert.False(secondTask.IsCompleted);

        release.TrySetResult();

        var results = await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.All(results, result => Assert.Equal(ActionStatus.Ok, result.Status));
        Assert.Equal(new[] { "camera.off", "camera.on" }, order);
        Assert.Equal(new[] { "camera.off", "camera.on" }, events.Select(completed => completed.ActionId));
    }

    [Fact]
    public async Task StopAndDrain_WaitsForInFlightHandlerAndRejectsSubsequentEnqueues()
    {
        var time = new ManualTimeProvider();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new FakeActionHandler("device-disable", async (_, _) =>
        {
            started.TrySetResult();
            await release.Task.ConfigureAwait(false);
            return ActionHandlerResult.Ok("off");
        });

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions(), time);
        var events = new ConcurrentQueue<ActionCompleted>();
        dispatcher.Completed += events.Enqueue;

        var inFlight = dispatcher.EnqueueAsync(Request(handler));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var drainTask = Task.Run(() => dispatcher.StopAndDrain(TimeSpan.FromSeconds(5)));
        await Task.Delay(50);
        Assert.False(drainTask.IsCompleted);

        release.TrySetResult();

        Assert.True(await drainTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Single(events);

        var result = await inFlight.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ActionStatus.Ok, result.Status);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => dispatcher.EnqueueAsync(Request(handler)));
    }

    private static ActionRequest Request(
        IActionHandler handler,
        string actionId = "mic.off",
        string deviceKey = "audio-capture",
        ActionLayer layer = ActionLayer.L2Device,
        string trigger = "hotkey",
        TimeSpan? timeout = null)
        => new()
        {
            ActionId = actionId,
            DeviceKey = deviceKey,
            Layer = layer,
            Trigger = trigger,
            Handler = handler,
            Timeout = timeout,
        };

    private static ActionItemResult Item(
        string itemId,
        ActionStatus status,
        string? verifiedState = null,
        string? message = null)
        => new()
        {
            ItemId = itemId,
            Status = status,
            VerifiedState = verifiedState,
            Message = message,
        };
}
