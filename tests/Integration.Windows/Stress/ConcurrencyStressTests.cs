using System.Collections.Concurrent;
using System.Text.Json;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Core.Logging;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Integration.Windows.Recovery;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Ipc;
using Xunit;
using IpcRecordingLogger = DeviceControl.Integration.Windows.Ipc.RecordingLogger;

namespace DeviceControl.Integration.Windows.Stress;

[Collection(StressCollection.Name)]
public sealed class ConcurrencyStressTests
{
    [Fact]
    public async Task SameDeviceKey_TwentyConcurrentRequests_AreStrictlySerialized()
    {
        const int requestCount = 20;
        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
        {
            RepeatGuardWindow = TimeSpan.Zero,
        });

        var active = 0;
        var maxConcurrent = 0;
        var completedExecutions = 0;
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new StressDelegateActionHandler("endpoint-mute", async (_, ct) =>
        {
            var current = Interlocked.Increment(ref active);
            StressTestSupport.UpdateMax(ref maxConcurrent, current);
            try
            {
                if (Interlocked.Increment(ref completedExecutions) == 1)
                {
                    firstEntered.TrySetResult();
                    await releaseFirst.Task.WaitAsync(StressTestSupport.WaitTimeout, ct).ConfigureAwait(false);
                }
                else
                {
                    await Task.Delay(3, ct).ConfigureAwait(false);
                }

                return ActionHandlerResult.Ok("muted");
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = new Task<ActionResult>[requestCount];
        for (var i = 0; i < requestCount; i++)
        {
            var index = i;
            tasks[i] = Task.Run(async () =>
            {
                await startGate.Task.ConfigureAwait(false);
                return await dispatcher.EnqueueAsync(new ActionRequest
                {
                    ActionId = index % 2 == 0 ? "mic.off" : "mic.on",
                    DeviceKey = "mic",
                    Layer = ActionLayer.L2Device,
                    Trigger = AppHost.HotkeyTrigger,
                    Handler = handler,
                }).ConfigureAwait(false);
            });
        }

        startGate.TrySetResult();
        await firstEntered.Task.WaitAsync(StressTestSupport.WaitTimeout);

        // Let the remaining 19 callers contend while the first request is in flight.
        await Task.Delay(30);
        releaseFirst.TrySetResult();

        var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, Volatile.Read(ref maxConcurrent));
        Assert.Equal(requestCount, Volatile.Read(ref completedExecutions));
        Assert.All(results, r =>
        {
            Assert.Equal(ActionStatus.Ok, r.Status);
            Assert.Null(r.Failure);
        });
    }

    [Fact]
    public async Task DisjointDeviceFamilies_ExecuteConcurrentlyWithoutCrossFamilyBlocking()
    {
        var families = new[]
        {
            ("mic.off", "mic", "muted"),
            ("camera.off", "camera", "1 disabled"),
            ("bluetooth.off", "bluetooth", "off"),
            ("wifi.off", "wifi", "1 disabled"),
            ("ethernet.off", "ethernet", "1 disabled"),
        };

        using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
        {
            RepeatGuardWindow = TimeSpan.Zero,
        });

        var active = 0;
        var maxConcurrent = 0;
        using var countdown = new CountdownEvent(families.Length);
        var allEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = families.Select(family => Task.Run(async () =>
        {
            var handler = new StressDelegateActionHandler("stress-" + family.Item2, async (_, ct) =>
            {
                var current = Interlocked.Increment(ref active);
                StressTestSupport.UpdateMax(ref maxConcurrent, current);
                try
                {
                    if (countdown.Signal())
                    {
                        allEntered.TrySetResult();
                    }

                    await allEntered.Task.WaitAsync(StressTestSupport.WaitTimeout, ct).ConfigureAwait(false);
                    return ActionHandlerResult.Ok(family.Item3);
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            });

            await startGate.Task.ConfigureAwait(false);
            return await dispatcher.EnqueueAsync(new ActionRequest
            {
                ActionId = family.Item1,
                DeviceKey = family.Item2,
                Layer = ActionLayer.L2Device,
                Trigger = AppHost.PanicTrigger,
                Handler = handler,
            }).ConfigureAwait(false);
        })).ToArray();

        startGate.TrySetResult();
        var results = await Task.WhenAll(tasks).WaitAsync(StressTestSupport.WaitTimeout);

        Assert.True(countdown.IsSet);
        Assert.True(
            Volatile.Read(ref maxConcurrent) >= 4,
            $"Expected >= 4 concurrent family handlers, observed {maxConcurrent}.");
        Assert.Equal(families.Length, Volatile.Read(ref maxConcurrent));
        Assert.All(results, r =>
        {
            Assert.Equal(ActionStatus.Ok, r.Status);
            Assert.Null(r.Failure);
        });
    }

    [Fact]
    public async Task ConcurrentIpcBurstsWithIdleTimeouts_ReconnectCleanlyWithoutBrokenPipesOrBackoff()
    {
        using var recovery = new RecoveryHarness();
        await recovery.Coordinator.InitializeAsync();

        var executor = new ConcurrentFakeExecutor();
        await using var server = await RunningIpcServer.StartAsync(
            idleTimeout: TimeSpan.FromMilliseconds(120),
            recovery: () => recovery.Coordinator,
            actions: () => executor,
            maxConcurrentConnections: IpcServerOptions.Default.MaxConcurrentConnections);

        var clientLogger = new IpcRecordingLogger();
        var appInstanceId = Guid.NewGuid();

        await using var heartbeatClient = new IpcClient(CreateClientOptions(server.PipeName, persist: true), clientLogger);
        await using var statusClient = new IpcClient(CreateClientOptions(server.PipeName, persist: true), clientLogger);
        await using var cameraClient = new IpcClient(CreateClientOptions(server.PipeName, persist: false), clientLogger);
        await using var wifiClient = new IpcClient(CreateClientOptions(server.PipeName, persist: false), clientLogger);
        await using var ethernetClient = new IpcClient(CreateClientOptions(server.PipeName, persist: false), clientLogger);

        const int burstCount = 6;
        const int cyclesPerBurst = 6; // 36 parallel cycles total
        var observedIdleCloses = 0;

        for (var burst = 0; burst < burstCount; burst++)
        {
            var burstTasks = new List<Task>(cyclesPerBurst * 5);
            for (var cycle = 0; cycle < cyclesPerBurst; cycle++)
            {
                burstTasks.Add(SendActionAndAssertAsync(cameraClient, "camera.off"));
                burstTasks.Add(SendActionAndAssertAsync(wifiClient, "wifi.off"));
                burstTasks.Add(SendActionAndAssertAsync(ethernetClient, "ethernet.off"));
                burstTasks.Add(SendHeartbeatAndAssertAsync(heartbeatClient, appInstanceId));
                burstTasks.Add(SendStatusAndAssertAsync(statusClient));
            }

            await Task.WhenAll(burstTasks).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal(TimeSpan.Zero, heartbeatClient.ReconnectDelay);
            Assert.Equal(TimeSpan.Zero, statusClient.ReconnectDelay);
            Assert.Equal(TimeSpan.Zero, cameraClient.ReconnectDelay);
            Assert.Equal(TimeSpan.Zero, wifiClient.ReconnectDelay);
            Assert.Equal(TimeSpan.Zero, ethernetClient.ReconnectDelay);

            if (burst < burstCount - 1)
            {
                // Exceed the server's 120 ms idleTimeout so both persistent pipes close and test stale reconnect.
                await Task.Delay(175);
                var previousIdleCount = observedIdleCloses;
                await StressTestSupport.WaitUntilAsync(
                    () =>
                    {
                        observedIdleCloses = server.Logger.Entries.Count(e => e.Event == "ipc.client.idle");
                        return observedIdleCloses > previousIdleCount;
                    },
                    "server idle-timeout disconnect on persistent clients",
                    TimeSpan.FromSeconds(2));
            }
        }

        Assert.Equal(burstCount * cyclesPerBurst * 3, executor.CallCount);
        Assert.True(observedIdleCloses >= burstCount - 1);
        Assert.DoesNotContain(
            clientLogger.Entries,
            e => (e.Message ?? string.Empty).Contains("Pipe is broken", StringComparison.OrdinalIgnoreCase)
                 || e.Event is "ipc.client.failed" or "ipc.client.unavailable");
        Assert.DoesNotContain(
            server.Logger.Entries,
            e => e.Level >= LogLevel.Error);
    }

    private static IpcClientOptions CreateClientOptions(string pipeName, bool persist) => new()
    {
        PipeName = pipeName,
        ConnectTimeout = TimeSpan.FromSeconds(2),
        RequestTimeout = TimeSpan.FromSeconds(5),
        PersistConnection = persist,
        RequirePrivilegedServer = false,
    };

    private static async Task SendActionAndAssertAsync(IpcClient client, string actionId)
    {
        var payload = JsonSerializer.SerializeToElement(
            new IpcActionPayload { ActionId = actionId, Trigger = AppHost.PanicTrigger },
            IpcJson.Options);

        var result = await client.RequestAsync(IpcOperations.Action, payload, CancellationToken.None)
            .AsTask()
            .ConfigureAwait(false);

        Assert.True(result.IsAnswered, $"{actionId} unanswered: {result.FailureMessage}");
        Assert.True(result.IsSuccess, $"{actionId} failed: {result.ServiceError?.Message ?? result.FailureMessage}");
        Assert.Null(result.Failure);
        Assert.True(
            IpcPayload.TryRead(result.Response!.Payload, out IpcActionResultPayload? actionResult, out var error),
            error);
        Assert.Equal(ActionStatus.Ok, actionResult!.Status);
        Assert.Equal("1 disabled", actionResult.VerifiedState);
    }

    private static async Task SendHeartbeatAndAssertAsync(IpcClient client, Guid appInstanceId)
    {
        var payload = JsonSerializer.SerializeToElement(
            new IpcHeartbeatPayload { AppInstanceId = appInstanceId },
            IpcJson.Options);

        var result = await client.RequestAsync(IpcOperations.Heartbeat, payload, CancellationToken.None)
            .AsTask()
            .ConfigureAwait(false);

        Assert.True(result.IsAnswered, $"heartbeat unanswered: {result.FailureMessage}");
        Assert.True(result.IsSuccess, $"heartbeat failed: {result.ServiceError?.Message ?? result.FailureMessage}");
        Assert.Null(result.Failure);
    }

    private static async Task SendStatusAndAssertAsync(IpcClient client)
    {
        var result = await client.StatusAsync(CancellationToken.None)
            .AsTask()
            .ConfigureAwait(false);

        Assert.True(result.IsAnswered, $"status unanswered: {result.FailureMessage}");
        Assert.True(result.IsSuccess, $"status failed: {result.ServiceError?.Message ?? result.FailureMessage}");
        Assert.Null(result.Failure);
    }

    private sealed class ConcurrentFakeExecutor : IActionCommandExecutor
    {
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public bool CanExecute(string actionId) =>
            actionId.StartsWith("camera.", StringComparison.Ordinal)
            || actionId.StartsWith("wifi.", StringComparison.Ordinal)
            || actionId.StartsWith("ethernet.", StringComparison.Ordinal);

        public async ValueTask<ActionCommandOutcome> ExecuteAsync(
            ActionCommand command,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _callCount);
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            return new ActionCommandOutcome
            {
                Mechanism = "device-disable",
                Result = ActionHandlerResult.Ok("1 disabled"),
            };
        }
    }
}
