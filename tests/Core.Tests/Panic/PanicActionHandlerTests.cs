using System.Collections.Concurrent;
using System.Diagnostics;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Core.Panic;
using Xunit;

namespace DeviceControl.Core.Tests.Panic;

public sealed class PanicActionHandlerTests
{
    private static readonly ActionContext DefaultPanicContext = new()
    {
        ActionId = ConfigActionCatalog.PanicAll,
        DeviceKey = "panic",
        Layer = ActionLayer.L1OperatingSystem,
        Trigger = "hotkey",
    };

    [Fact]
    public void Constructor_ExposesExpectedMetadataAndDefaults()
    {
        var handler = new PanicActionHandler(
            () => new ConfigPanic(),
            (actionId, _, _) => Task.FromResult(OkResult(actionId, "off")));

        Assert.Equal("panic-composite", PanicActionHandler.MechanismName);
        Assert.Equal(ConfigActionCatalog.PanicAll, PanicActionHandler.ActionId);
        Assert.Equal(PanicActionHandler.MechanismName, handler.Mechanism);
    }

    [Fact]
    public void Constructor_InvalidArguments_Throws()
    {
        Func<ConfigPanic> configProvider = () => new ConfigPanic();
        Func<string, string, CancellationToken, Task<ActionResult>> executor =
            (id, _, _) => Task.FromResult(OkResult(id, "off"));

        Assert.Throws<ArgumentNullException>(() => new PanicActionHandler(null!, executor));
        Assert.Throws<ArgumentNullException>(() => new PanicActionHandler(configProvider, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PanicActionHandler(configProvider, executor, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PanicActionHandler(configProvider, executor, TimeSpan.FromSeconds(-1)));
    }

    [Fact]
    public async Task ExecuteAsync_AllMembersSucceed_ExecutesInParallelAndReturnsOk()
    {
        var expectedIds = new[]
        {
            "mic.off",
            "camera.off",
            "bluetooth.off",
            "wifi.off",
            "ethernet.off",
        };

        var enteredCount = 0;
        var allEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var capturedTriggers = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        var handler = new PanicActionHandler(
            () => new ConfigPanic(),
            async (memberActionId, trigger, ct) =>
            {
                capturedTriggers[memberActionId] = trigger;
                if (Interlocked.Increment(ref enteredCount) == expectedIds.Length)
                {
                    allEntered.TrySetResult();
                }

                await allEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return OkResult(memberActionId, VerifiedLabelFor(memberActionId));
            });

        var result = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("5/5 off", result.VerifiedState);
        Assert.Equal(expectedIds, result.Items.Select(i => i.ItemId));
        Assert.All(result.Items, item =>
        {
            Assert.Equal(ActionStatus.Ok, item.Status);
            Assert.Equal(VerifiedLabelFor(item.ItemId), item.VerifiedState);
        });
        Assert.All(expectedIds, id => Assert.Equal("hotkey", capturedTriggers[id]));
        Assert.Contains("5/5 off", result.Message, StringComparison.Ordinal);
        Assert.Contains("mic.off=ok", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_OneMemberFails_ReturnsPartialWithPerItemResults()
    {
        var handler = new PanicActionHandler(
            () => new ConfigPanic(),
            (memberActionId, _, _) =>
            {
                if (memberActionId == "camera.off")
                {
                    return Task.FromResult(FailedResult(
                        memberActionId,
                        "Device busy",
                        detail: "Camera driver refused disable."));
                }

                return Task.FromResult(OkResult(memberActionId, VerifiedLabelFor(memberActionId)));
            });

        var result = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.Equal("4/5 off, 1 failed", result.VerifiedState);
        Assert.Equal(5, result.Items.Count);

        var cameraItem = Assert.Single(result.Items, i => i.ItemId == "camera.off");
        Assert.Equal(ActionStatus.Failed, cameraItem.Status);
        Assert.Equal("Device busy", cameraItem.Message);
        Assert.Equal("Camera driver refused disable.", cameraItem.Detail);

        Assert.Equal(4, result.Items.Count(i => i.Status == ActionStatus.Ok));
        Assert.Contains("camera.off", result.Message, StringComparison.Ordinal);
        Assert.Contains("camera.off=failed", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_ThrowingMember_DoesNotAbortOtherParallelCuts()
    {
        var handler = new PanicActionHandler(
            () => new ConfigPanic(),
            async (memberActionId, _, ct) =>
            {
                if (memberActionId == "bluetooth.off")
                {
                    throw new InvalidOperationException("WinRT radio access denied");
                }

                await Task.Delay(15, ct);
                return OkResult(memberActionId, VerifiedLabelFor(memberActionId));
            });

        var result = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.Equal("4/5 off, 1 failed", result.VerifiedState);
        Assert.Equal(4, result.Items.Count(i => i.Status == ActionStatus.Ok));

        var bluetoothItem = Assert.Single(result.Items, i => i.ItemId == "bluetooth.off");
        Assert.Equal(ActionStatus.Failed, bluetoothItem.Status);
        Assert.Contains("InvalidOperationException", bluetoothItem.Message, StringComparison.Ordinal);
        Assert.Contains("WinRT radio access denied", bluetoothItem.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_MemberReturnsPartial_AggregatesAsPartial()
    {
        var handler = new PanicActionHandler(
            () => new ConfigPanic(),
            (memberActionId, _, _) =>
            {
                if (memberActionId == "mic.off")
                {
                    return Task.FromResult(new ActionResult
                    {
                        ActionId = memberActionId,
                        DeviceKey = "mic",
                        Layer = ActionLayer.L1OperatingSystem,
                        Status = ActionStatus.Partial,
                        Mechanism = "endpoint-mute",
                        Duration = TimeSpan.FromMilliseconds(10),
                        VerifiedState = "1/2 muted",
                        Message = "One capture endpoint failed to mute.",
                    });
                }

                return Task.FromResult(OkResult(memberActionId, VerifiedLabelFor(memberActionId)));
            });

        var result = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.Equal("4/5 off, 1 partial", result.VerifiedState);

        var micItem = Assert.Single(result.Items, i => i.ItemId == "mic.off");
        Assert.Equal(ActionStatus.Partial, micItem.Status);
        Assert.Equal("1/2 muted", micItem.VerifiedState);
    }

    [Fact]
    public async Task ExecuteAsync_MemberReportsOkWithoutVerifiedState_TreatedAsFailed()
    {
        var handler = new PanicActionHandler(
            () => new ConfigPanic { Includes = new[] { ConfigPanicCategory.Mic, ConfigPanicCategory.Camera } },
            (memberActionId, _, _) =>
            {
                if (memberActionId == "mic.off")
                {
                    return Task.FromResult(OkResult(memberActionId, "   "));
                }

                return Task.FromResult(OkResult(memberActionId, "1 disabled"));
            });

        var result = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);

        Assert.Equal(ActionStatus.Partial, result.Status);
        var micItem = Assert.Single(result.Items, i => i.ItemId == "mic.off");
        Assert.Equal(ActionStatus.Failed, micItem.Status);
        Assert.Null(micItem.VerifiedState);
    }

    [Fact]
    public async Task ExecuteAsync_AllMembersFail_ReturnsFailed()
    {
        var handler = new PanicActionHandler(
            () => new ConfigPanic(),
            (memberActionId, _, _) => Task.FromResult(FailedResult(memberActionId, $"{memberActionId} failed")));

        var result = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal("0/5 off, 5 failed", result.VerifiedState);
        Assert.Equal(5, result.Items.Count);
        Assert.All(result.Items, item => Assert.Equal(ActionStatus.Failed, item.Status));
    }

    [Fact]
    public async Task ExecuteAsync_GlobalTimeoutWithCooperativeSlowMember_CompletesWithinBudgetAsPartial()
    {
        var slowMemberCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new PanicActionHandler(
            () => new ConfigPanic(),
            async (memberActionId, _, ct) =>
            {
                if (memberActionId == "wifi.off")
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(30), ct);
                    }
                    catch (OperationCanceledException)
                    {
                        slowMemberCancelled.TrySetResult();
                        throw;
                    }
                }

                return OkResult(memberActionId, VerifiedLabelFor(memberActionId));
            },
            globalTimeout: TimeSpan.FromMilliseconds(120));

        var sw = Stopwatch.StartNew();
        var result = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Expected completion within budget, elapsed {sw.Elapsed}.");
        await slowMemberCancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.Equal("4/5 off, 1 failed", result.VerifiedState);
        Assert.Equal(4, result.Items.Count(i => i.Status == ActionStatus.Ok));

        var wifiItem = Assert.Single(result.Items, i => i.ItemId == "wifi.off");
        Assert.Equal(ActionStatus.Failed, wifiItem.Status);
        Assert.Null(wifiItem.VerifiedState);
        Assert.Contains("Timed out", wifiItem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_GlobalTimeoutWithHungSlowMember_CompletesWithinBudgetAsPartial()
    {
        var releaseHungMember = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            var handler = new PanicActionHandler(
                () => new ConfigPanic(),
                async (memberActionId, _, _) =>
                {
                    if (memberActionId == "ethernet.off")
                    {
                        await releaseHungMember.Task;
                    }

                    return OkResult(memberActionId, VerifiedLabelFor(memberActionId));
                },
                globalTimeout: TimeSpan.FromMilliseconds(120));

            var sw = Stopwatch.StartNew();
            var result = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Expected completion within budget, elapsed {sw.Elapsed}.");
            Assert.Equal(ActionStatus.Partial, result.Status);
            Assert.Equal("4/5 off, 1 failed", result.VerifiedState);

            var ethernetItem = Assert.Single(result.Items, i => i.ItemId == "ethernet.off");
            Assert.Equal(ActionStatus.Failed, ethernetItem.Status);
            Assert.Contains("Timed out", ethernetItem.Message, StringComparison.Ordinal);
        }
        finally
        {
            releaseHungMember.TrySetResult();
        }
    }

    [Fact]
    public async Task ExecuteAsync_CustomSubsetDeduplicatesAndReadsLiveConfig()
    {
        var currentConfig = new ConfigPanic
        {
            Includes = new[]
            {
                ConfigPanicCategory.Camera,
                ConfigPanicCategory.Mic,
                ConfigPanicCategory.Camera,
            },
        };

        var invoked = new ConcurrentQueue<string>();
        var handler = new PanicActionHandler(
            () => currentConfig,
            (memberActionId, _, _) =>
            {
                invoked.Enqueue(memberActionId);
                return Task.FromResult(OkResult(memberActionId, VerifiedLabelFor(memberActionId)));
            });

        var first = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, first.Status);
        Assert.Equal("2/2 off", first.VerifiedState);
        Assert.Equal(new[] { "camera.off", "mic.off" }, first.Items.Select(i => i.ItemId));
        Assert.Equal(2, invoked.Count);

        invoked.Clear();
        currentConfig = new ConfigPanic { Includes = new[] { ConfigPanicCategory.Wifi } };

        var second = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, second.Status);
        Assert.Equal("1/1 off", second.VerifiedState);
        Assert.Equal(new[] { "wifi.off" }, second.Items.Select(i => i.ItemId));
        Assert.Single(invoked);
    }

    [Fact]
    public async Task ExecuteAsync_EmptyMembership_ReturnsFailedWithoutInvokingMembers()
    {
        var invoked = 0;
        var handler = new PanicActionHandler(
            () => new ConfigPanic { Includes = Array.Empty<ConfigPanicCategory>() },
            (memberActionId, _, _) =>
            {
                Interlocked.Increment(ref invoked);
                return Task.FromResult(OkResult(memberActionId, "off"));
            });

        var result = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Null(result.VerifiedState);
        Assert.Empty(result.Items);
        Assert.Equal(0, invoked);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public async Task ExecuteAsync_MemberSuppressedByRepeatGuard_ReportedHonestlyAsFailedInPartial()
    {
        var handler = new PanicActionHandler(
            () => new ConfigPanic(),
            (memberActionId, _, _) =>
            {
                if (memberActionId == "mic.off")
                {
                    return Task.FromResult(new ActionResult
                    {
                        ActionId = memberActionId,
                        DeviceKey = "mic",
                        Layer = ActionLayer.L1OperatingSystem,
                        Status = ActionStatus.Failed,
                        Mechanism = "endpoint-mute",
                        Duration = TimeSpan.Zero,
                        VerifiedState = null,
                        Message = "The request was suppressed by the repeat guard.",
                        Detail = "Action 'mic.off' on device 'mic' was already accepted within the 300ms window.",
                        Failure = ActionFailureKind.SuppressedByRepeatGuard,
                    });
                }

                return Task.FromResult(OkResult(memberActionId, VerifiedLabelFor(memberActionId)));
            });

        var result = await handler.ExecuteAsync(DefaultPanicContext, CancellationToken.None);

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.Equal("4/5 off, 1 failed", result.VerifiedState);

        var micItem = Assert.Single(result.Items, i => i.ItemId == "mic.off");
        Assert.Equal(ActionStatus.Failed, micItem.Status);
        Assert.Null(micItem.VerifiedState);
        Assert.Contains("repeat guard", micItem.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecuteAsync_ConsecutivePanicRuns_RespectRepeatGuardAndSucceedAfterWindow()
    {
        var timeProvider = new ManualTimeProvider();
        using var dispatcher = new ActionDispatcher(
            new ActionDispatcherOptions { RepeatGuardWindow = TimeSpan.FromMilliseconds(300) },
            timeProvider);

        var executionCount = 0;
        var panicHandler = new PanicActionHandler(
            () => new ConfigPanic { Includes = new[] { ConfigPanicCategory.Mic, ConfigPanicCategory.Camera } },
            (memberActionId, trigger, ct) => dispatcher.EnqueueAsync(new ActionRequest
            {
                ActionId = memberActionId,
                DeviceKey = DeviceKeyFor(memberActionId),
                Layer = LayerFor(memberActionId),
                Trigger = trigger,
                Timeout = Timeout.InfiniteTimeSpan,
                Handler = new StubActionHandler(
                    "stub",
                    (_, _) =>
                    {
                        Interlocked.Increment(ref executionCount);
                        return ValueTask.FromResult(ActionHandlerResult.Ok(VerifiedLabelFor(memberActionId)));
                    }),
            }, ct));

        var first = await dispatcher.EnqueueAsync(new ActionRequest
        {
            ActionId = PanicActionHandler.ActionId,
            DeviceKey = "panic",
            Layer = ActionLayer.L1OperatingSystem,
            Trigger = "hotkey",
            Timeout = Timeout.InfiniteTimeSpan,
            Handler = panicHandler,
        });

        Assert.Equal(ActionStatus.Ok, first.Status);
        Assert.Equal(2, executionCount);

        timeProvider.Advance(TimeSpan.FromMilliseconds(100));

        var suppressed = await dispatcher.EnqueueAsync(new ActionRequest
        {
            ActionId = PanicActionHandler.ActionId,
            DeviceKey = "panic",
            Layer = ActionLayer.L1OperatingSystem,
            Trigger = "hotkey",
            Timeout = Timeout.InfiniteTimeSpan,
            Handler = panicHandler,
        });

        Assert.Equal(ActionStatus.Failed, suppressed.Status);
        Assert.Equal(ActionFailureKind.SuppressedByRepeatGuard, suppressed.Failure);
        Assert.Equal(2, executionCount);

        timeProvider.Advance(TimeSpan.FromMilliseconds(250));

        var second = await dispatcher.EnqueueAsync(new ActionRequest
        {
            ActionId = PanicActionHandler.ActionId,
            DeviceKey = "panic",
            Layer = ActionLayer.L1OperatingSystem,
            Trigger = "hotkey",
            Timeout = Timeout.InfiniteTimeSpan,
            Handler = panicHandler,
        });

        Assert.Equal(ActionStatus.Ok, second.Status);
        Assert.Equal("2/2 off", second.VerifiedState);
        Assert.Equal(4, executionCount);
    }

    [Fact]
    public async Task ExecuteAsync_WithRealActionDispatcher_SerializesBehindInFlightToggleWithoutDeadlock()
    {
        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
        {
            RepeatGuardWindow = TimeSpan.Zero,
        });

        var toggleEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseToggle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nonMicDone = 0;
        var allNonMicCompletedWhileToggleBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeline = new ConcurrentQueue<string>();

        var registry = new ActionHandlerRegistry();
        registry.Register("mic.toggle", new StubActionHandler(
            "endpoint-mute",
            async (_, ct) =>
            {
                timeline.Enqueue("mic.toggle:start");
                toggleEntered.TrySetResult();
                await releaseToggle.Task.WaitAsync(ct);
                timeline.Enqueue("mic.toggle:end");
                return ActionHandlerResult.Ok("muted");
            }));

        foreach (var category in ConfigPanic.DefaultIncludes)
        {
            var actionId = ConfigActionCatalog.OffActionId(category);
            registry.Register(actionId, new StubActionHandler(
                actionId == "camera.off" || actionId == "wifi.off" || actionId == "ethernet.off"
                    ? "device-disable"
                    : "stub",
                (_, _) =>
                {
                    timeline.Enqueue($"{actionId}:run");
                    if (actionId != "mic.off" && Interlocked.Increment(ref nonMicDone) == 4)
                    {
                        allNonMicCompletedWhileToggleBlocked.TrySetResult();
                    }

                    return ValueTask.FromResult(ActionHandlerResult.Ok(VerifiedLabelFor(actionId)));
                }));
        }

        var panicHandler = new PanicActionHandler(
            () => new ConfigPanic(),
            (memberActionId, trigger, ct) =>
            {
                Assert.True(registry.TryResolve(memberActionId, out var memberHandler));
                return dispatcher.EnqueueAsync(new ActionRequest
                {
                    ActionId = memberActionId,
                    DeviceKey = DeviceKeyFor(memberActionId),
                    Layer = LayerFor(memberActionId),
                    Trigger = trigger,
                    Handler = memberHandler,
                }, ct);
            });
        registry.Register(PanicActionHandler.ActionId, panicHandler);

        var toggleTask = dispatcher.EnqueueAsync(new ActionRequest
        {
            ActionId = "mic.toggle",
            DeviceKey = "mic",
            Layer = ActionLayer.L1OperatingSystem,
            Trigger = "hotkey",
            Handler = Resolve(registry, "mic.toggle"),
        });

        await toggleEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var panicTask = dispatcher.EnqueueAsync(new ActionRequest
        {
            ActionId = PanicActionHandler.ActionId,
            DeviceKey = "panic",
            Layer = ActionLayer.L1OperatingSystem,
            Trigger = "hotkey",
            Timeout = dispatcher.Options.PanicTimeout,
            Handler = panicHandler,
        });

        // All four non-mic families run in parallel without waiting for the in-flight mic.toggle.
        await allNonMicCompletedWhileToggleBlocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(panicTask.IsCompleted);
        Assert.DoesNotContain("mic.off:run", timeline);

        releaseToggle.TrySetResult();

        var toggleResult = await toggleTask.WaitAsync(TimeSpan.FromSeconds(5));
        var panicResult = await panicTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(ActionStatus.Ok, toggleResult.Status);
        Assert.Equal(ActionStatus.Ok, panicResult.Status);
        Assert.Equal("5/5 off", panicResult.VerifiedState);
        Assert.Equal(5, panicResult.Items.Count);
        Assert.All(panicResult.Items, i => Assert.Equal(ActionStatus.Ok, i.Status));

        var events = timeline.ToArray();
        var toggleEndIndex = Array.IndexOf(events, "mic.toggle:end");
        var micOffIndex = Array.IndexOf(events, "mic.off:run");
        Assert.True(toggleEndIndex >= 0 && micOffIndex > toggleEndIndex,
            "mic.off must execute strictly after the in-flight mic.toggle completes.");
    }

    [Fact]
    public async Task ExecuteAsync_WithRealActionDispatcher_TimeoutOnBlockedDeviceQueue_ReturnsPartial()
    {
        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
        {
            RepeatGuardWindow = TimeSpan.Zero,
        });

        var toggleEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseToggle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            var micToggleTask = dispatcher.EnqueueAsync(new ActionRequest
            {
                ActionId = "mic.toggle",
                DeviceKey = "mic",
                Layer = ActionLayer.L1OperatingSystem,
                Trigger = "hotkey",
                Handler = new StubActionHandler(
                    "endpoint-mute",
                    async (_, ct) =>
                    {
                        toggleEntered.TrySetResult();
                        await releaseToggle.Task.WaitAsync(ct);
                        return ActionHandlerResult.Ok("muted");
                    }),
            });

            await toggleEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var panicHandler = new PanicActionHandler(
                () => new ConfigPanic(),
                (memberActionId, trigger, ct) => dispatcher.EnqueueAsync(new ActionRequest
                {
                    ActionId = memberActionId,
                    DeviceKey = DeviceKeyFor(memberActionId),
                    Layer = LayerFor(memberActionId),
                    Trigger = trigger,
                    Handler = new StubActionHandler(
                        "stub",
                        (_, _) => ValueTask.FromResult(ActionHandlerResult.Ok(VerifiedLabelFor(memberActionId)))),
                }, ct),
                globalTimeout: TimeSpan.FromMilliseconds(150));

            var panicResult = await dispatcher.EnqueueAsync(new ActionRequest
            {
                ActionId = PanicActionHandler.ActionId,
                DeviceKey = "panic",
                Layer = ActionLayer.L1OperatingSystem,
                Trigger = "hotkey",
                Timeout = TimeSpan.FromSeconds(5),
                Handler = panicHandler,
            }).WaitAsync(TimeSpan.FromSeconds(3));

            Assert.Equal(ActionStatus.Partial, panicResult.Status);
            Assert.Equal("4/5 off, 1 failed", panicResult.VerifiedState);

            var micItem = Assert.Single(panicResult.Items, i => i.ItemId == "mic.off");
            Assert.Equal(ActionStatus.Failed, micItem.Status);
            Assert.Contains("Timed out", micItem.Message, StringComparison.Ordinal);

            releaseToggle.TrySetResult();
            var toggleResult = await micToggleTask.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(ActionStatus.Ok, toggleResult.Status);
        }
        finally
        {
            releaseToggle.TrySetResult();
        }
    }

    private static IActionHandler Resolve(ActionHandlerRegistry registry, string actionId)
    {
        Assert.True(registry.TryResolve(actionId, out var handler));
        return handler;
    }

    private static string DeviceKeyFor(string actionId) =>
        actionId.Split('.')[0];

    private static ActionLayer LayerFor(string actionId) =>
        actionId switch
        {
            "camera.off" or "wifi.off" or "ethernet.off" => ActionLayer.L2Device,
            _ => ActionLayer.L1OperatingSystem,
        };

    private static string VerifiedLabelFor(string actionId) =>
        actionId switch
        {
            "mic.off" => "muted",
            "bluetooth.off" => "off",
            _ => "1 disabled",
        };

    private static ActionResult OkResult(string actionId, string verifiedState) =>
        new()
        {
            ActionId = actionId,
            DeviceKey = DeviceKeyFor(actionId),
            Layer = LayerFor(actionId),
            Status = ActionStatus.Ok,
            Mechanism = "stub",
            Duration = TimeSpan.FromMilliseconds(5),
            VerifiedState = verifiedState,
            Message = $"{actionId} verified {verifiedState}.",
        };

    private static ActionResult FailedResult(string actionId, string message, string? detail = null) =>
        new()
        {
            ActionId = actionId,
            DeviceKey = DeviceKeyFor(actionId),
            Layer = LayerFor(actionId),
            Status = ActionStatus.Failed,
            Mechanism = "stub",
            Duration = TimeSpan.FromMilliseconds(5),
            Message = message,
            Detail = detail,
        };

    private sealed class StubActionHandler : IActionHandler
    {
        private readonly Func<ActionContext, CancellationToken, ValueTask<ActionHandlerResult>> _execute;

        public StubActionHandler(
            string mechanism,
            Func<ActionContext, CancellationToken, ValueTask<ActionHandlerResult>> execute)
        {
            Mechanism = mechanism;
            _execute = execute;
        }

        public string Mechanism { get; }

        public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken) =>
            _execute(context, cancellationToken);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _ticks = TimeSpan.FromSeconds(100).Ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public override DateTimeOffset GetUtcNow() =>
            new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero) + TimeSpan.FromTicks(GetTimestamp());

        public void Advance(TimeSpan delta) => Interlocked.Add(ref _ticks, delta.Ticks);
    }
}
