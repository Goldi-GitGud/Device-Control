using System.Text.Json;
using DeviceControl.App.Windows.Ipc;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Ipc;
using DeviceControl.Integration.Windows.Ipc;
using DeviceControl.Service.Windows.Actions;
using Xunit;
using RecordingLogger = DeviceControl.Integration.Windows.State.RecordingLogger;

namespace DeviceControl.Integration.Windows.Actions;

/// <summary>
/// The <c>action</c> operation over the real pipe: what the router refuses before anything is
/// touched, and what it returns when an executor runs.
/// </summary>
/// <remarks>
/// The executor is a stub here on purpose. The camera handler's own tests own the hardware path;
/// these tests own the contract: a bad payload never reaches an executor, a family this build
/// does not own is refused, and the response carries the readback rather than the request.
/// </remarks>
public sealed class ActionDispatchTests
{
    private static IpcClient NewClient(RunningIpcServer server) =>
        new(
            new IpcClientOptions
            {
                PipeName = server.PipeName,
                ConnectTimeout = TimeSpan.FromSeconds(2),
                RequestTimeout = TimeSpan.FromSeconds(5),
                RequirePrivilegedServer = false,
            },
            new RecordingLogger());

    private static JsonElement Payload(
        string actionId = "camera.off",
        string trigger = "hotkey") =>
        JsonSerializer.SerializeToElement(
            new IpcActionPayload { ActionId = actionId, Trigger = trigger },
            IpcJson.Options);

    [Fact]
    public async Task Action_BeforeTheExecutorExists_AnswersUnavailable()
    {
        await using var server = await RunningIpcServer.StartAsync(actions: () => null);
        await using var client = NewClient(server);

        var response = await client.RequestAsync(
            IpcOperations.Action,
            Payload(),
            CancellationToken.None);

        Assert.False(response.IsSuccess);
        Assert.Equal(IpcErrorCode.Unavailable, response.ServiceError!.Code);
        Assert.Contains(
            server.Logger.Entries,
            entry => entry.Event == "ipc.request.unavailable");
    }

    [Fact]
    public async Task Action_WithAMissingTrigger_IsMalformedAndNeverReachesTheExecutor()
    {
        var executor = new StubExecutor();
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);

        var response = await client.RequestAsync(
            IpcOperations.Action,
            JsonSerializer.SerializeToElement(new { actionId = "camera.off" }, IpcJson.Options),
            CancellationToken.None);

        Assert.False(response.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, response.ServiceError!.Code);
        Assert.Empty(executor.Calls);
    }

    [Fact]
    public async Task Action_WithAnIdOutsideTheDeviceCatalog_IsMalformed()
    {
        var executor = new StubExecutor();
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);

        // panic.all is orchestrated by the app; a user id is not the service's business.
        var panic = await client.RequestAsync(
            IpcOperations.Action,
            Payload(actionId: "panic.all"),
            CancellationToken.None);

        Assert.False(panic.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, panic.ServiceError!.Code);

        var custom = await client.RequestAsync(
            IpcOperations.Action,
            Payload(actionId: "my.custom"),
            CancellationToken.None);

        Assert.False(custom.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, custom.ServiceError!.Code);
        Assert.Empty(executor.Calls);
    }

    [Fact]
    public async Task Action_WithATriggerThatIsNotAToken_IsMalformed()
    {
        var executor = new StubExecutor();
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);

        var response = await client.RequestAsync(
            IpcOperations.Action,
            Payload(trigger: "two words"),
            CancellationToken.None);

        Assert.False(response.IsSuccess);
        Assert.Equal(IpcErrorCode.Malformed, response.ServiceError!.Code);
        Assert.Empty(executor.Calls);
    }

    [Fact]
    public async Task Action_ForAFamilyThisBuildDoesNotOwn_IsUnavailableAndNotAttempted()
    {
        var executor = new StubExecutor();
        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);

        var response = await client.RequestAsync(
            IpcOperations.Action,
            Payload(actionId: "mic.off"),
            CancellationToken.None);

        Assert.False(response.IsSuccess);
        Assert.Equal(IpcErrorCode.Unavailable, response.ServiceError!.Code);
        Assert.Empty(executor.Calls);
        Assert.Contains(
            server.Logger.Entries,
            entry => entry.Event == "ipc.request.refused");
    }

    [Fact]
    public async Task Action_ReturnsTheReadbackAndTheMechanism()
    {
        var executor = new StubExecutor
        {
            Handler = (_, _) => ValueTask.FromResult(
                new ActionCommandOutcome
                {
                    Mechanism = "device-disable",
                    Result = ActionHandlerResult.Partial(
                        "1 disabled, 1 failed",
                        [
                            new ActionItemResult
                            {
                                ItemId = "camera-a",
                                Status = ActionStatus.Ok,
                                VerifiedState = "disabled",
                            },
                            new ActionItemResult
                            {
                                ItemId = "camera-b",
                                Status = ActionStatus.Failed,
                                VerifiedState = "enabled",
                                Message = "The device refused the disable request.",
                            },
                        ],
                        "Camera 2 could not be disabled.",
                        "setupapi: 5"),
                }),
        };

        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);

        var response = await client.RequestAsync(
            IpcOperations.Action,
            Payload(),
            CancellationToken.None);

        Assert.True(response.IsSuccess, response.FailureMessage);
        Assert.True(
            IpcPayload.TryRead(
                response.Response!.Payload,
                out IpcActionResultPayload? result,
                out var problem),
            problem);

        Assert.Equal(ActionStatus.Partial, result!.Status);
        Assert.Equal("device-disable", result.Mechanism);
        Assert.Equal("1 disabled, 1 failed", result.VerifiedState);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(ActionStatus.Failed, result.Items[1].Status);
        Assert.Equal("enabled", result.Items[1].VerifiedState);

        var command = Assert.Single(executor.Calls);
        Assert.Equal("camera.off", command.ActionId);
        Assert.Equal("hotkey", command.Trigger);
        Assert.False(string.IsNullOrWhiteSpace(command.Caller));
    }

    [Fact]
    public async Task Action_WhenTheExecutorThrows_IsInternalNotASuccess()
    {
        var executor = new StubExecutor
        {
            Handler = (_, _) => throw new InvalidOperationException("boom"),
        };

        await using var server = await RunningIpcServer.StartAsync(actions: () => executor);
        await using var client = NewClient(server);

        var response = await client.RequestAsync(
            IpcOperations.Action,
            Payload(),
            CancellationToken.None);

        Assert.False(response.IsSuccess);
        Assert.Equal(IpcErrorCode.Internal, response.ServiceError!.Code);
        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.request.failed");
    }

    [Fact]
    public async Task Action_ThatExceedsItsBudget_ReturnsTimeout()
    {
        var executor = new StubExecutor
        {
            Handler = async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30), token);
                return new ActionCommandOutcome
                {
                    Mechanism = "device-disable",
                    Result = ActionHandlerResult.Ok("disabled"),
                };
            },
        };

        await using var server = await RunningIpcServer.StartAsync(
            actions: () => executor,
            actionTimeout: TimeSpan.FromMilliseconds(100));
        await using var client = NewClient(server);

        var response = await client.RequestAsync(
            IpcOperations.Action,
            Payload(),
            CancellationToken.None);

        Assert.False(response.IsSuccess);
        Assert.Equal(IpcErrorCode.Timeout, response.ServiceError!.Code);
        Assert.Contains(server.Logger.Entries, entry => entry.Event == "ipc.request.timeout");
    }

    /// <summary>
    /// Answers only for the camera family, like the production executor will until the network
    /// milestone joins it.
    /// </summary>
    private sealed class StubExecutor : IActionCommandExecutor
    {
        public List<ActionCommand> Calls { get; } = [];

        public Func<ActionCommand, CancellationToken, ValueTask<ActionCommandOutcome>>? Handler
        {
            get;
            set;
        }

        public bool CanExecute(string actionId) =>
            actionId.StartsWith("camera.", StringComparison.Ordinal);

        public ValueTask<ActionCommandOutcome> ExecuteAsync(
            ActionCommand command,
            CancellationToken cancellationToken)
        {
            Calls.Add(command);

            return Handler is null
                ? ValueTask.FromResult(
                    new ActionCommandOutcome
                    {
                        Mechanism = "device-disable",
                        Result = ActionHandlerResult.Ok("disabled"),
                    })
                : Handler(command, cancellationToken);
        }
    }
}
