using DeviceControl.App.Windows.Actions.Bluetooth;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Windows.Bluetooth;
using Xunit;

namespace DeviceControl.Integration.Windows.Bluetooth;

public sealed class BluetoothActionHandlerTests
{
    private static ActionContext Context(string actionId) =>
        new()
        {
            ActionId = actionId,
            DeviceKey = "bluetooth",
            Layer = ActionLayer.L2Device,
            Trigger = "hotkey",
        };

    private static BluetoothRadio Radio(string id, BluetoothRadioPower power) =>
        new() { Id = id, Name = id, Power = power };

    [Fact]
    public async Task Off_TurnsAnOnRadioOffAndReportsTheReadback()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.On));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OffActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("off 1/1", result.VerifiedState);
        var item = Assert.Single(result.Items);
        Assert.Equal("on", item.PriorState);
        Assert.Equal("off", item.VerifiedState);
        Assert.Equal(1, controller.SetCalls);
    }

    [Fact]
    public async Task Off_WithTargetDevice_TurnsOffOnlyTargetedRadioAndFailsClosedOnMissing()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("radio-1", BluetoothRadioPower.On));
        controller.Radios.Add(Radio("radio-2", BluetoothRadioPower.On));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OffActionId) with { TargetDevice = "radio-2" },
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(BluetoothRadioPower.On, controller.Radios[0].Power);
        Assert.Equal(BluetoothRadioPower.Off, controller.Radios[1].Power);

        var missing = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OffActionId) with { TargetDevice = "missing-radio" },
            CancellationToken.None);
        Assert.Equal(ActionStatus.Failed, missing.Status);
        Assert.Equal(BluetoothRadioPower.On, controller.Radios[0].Power);
    }

    [Fact]
    public async Task Off_WhenTheRadioIsAlreadyOff_DoesNotWrite()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.Off));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OffActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(0, controller.SetCalls);
        var item = Assert.Single(result.Items);
        Assert.Equal("off", item.PriorState);
        Assert.Equal("off", item.VerifiedState);
    }

    [Fact]
    public async Task On_TurnsAnOffRadioOn()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.Off));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OnActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(BluetoothRadioPower.On, controller.Radios[0].Power);
        Assert.Equal("on", Assert.Single(result.Items).VerifiedState);
    }

    [Fact]
    public async Task Toggle_TurnsEverythingOffWhenAnyRadioIsOn()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("left", BluetoothRadioPower.On));
        controller.Radios.Add(Radio("right", BluetoothRadioPower.Off));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.ToggleActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.All(controller.Radios, radio => Assert.Equal(BluetoothRadioPower.Off, radio.Power));
        Assert.Equal(1, controller.SetCalls);
    }

    [Fact]
    public async Task Toggle_TurnsOnWhenEveryRadioIsOff()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("left", BluetoothRadioPower.Off));
        controller.Radios.Add(Radio("right", BluetoothRadioPower.Off));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.ToggleActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.All(controller.Radios, radio => Assert.Equal(BluetoothRadioPower.On, radio.Power));
        Assert.Equal(2, controller.SetCalls);
    }

    [Fact]
    public async Task NoRadio_IsAnHonestNoOp()
    {
        var controller = new FakeRadioController();
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OffActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("no bluetooth radio", result.VerifiedState);
        Assert.Empty(result.Items);
        Assert.Equal(0, controller.SetCalls);
    }

    [Fact]
    public async Task DisabledRadio_IsNeverWrittenForOn()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.Disabled));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OnActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(0, controller.SetCalls);
        Assert.Equal("disabled", Assert.Single(result.Items).VerifiedState);
    }

    [Fact]
    public async Task DisabledRadio_AlreadyOffForTheOffAction()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.Disabled));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OffActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(0, controller.SetCalls);
        Assert.Equal("disabled", Assert.Single(result.Items).VerifiedState);
    }

    [Fact]
    public async Task UnknownRadioState_FailsWithoutWriting()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.Unknown));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OffActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(0, controller.SetCalls);
    }

    [Fact]
    public async Task RefusedWrite_IsReportedWithItsReason()
    {
        var controller = new FakeRadioController
        {
            Refusal = BluetoothRadioSetResult.Refused("access denied by policy"),
        };
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.On));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OffActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("access denied by policy", Assert.Single(result.Items).Detail);
    }

    [Fact]
    public async Task ReadbackThatDoesNotMove_FailsInsteadOfClaimingSuccess()
    {
        var controller = new FakeRadioController { AcceptButIgnoreWrites = true };
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.On));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OffActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(1, controller.SetCalls);
        Assert.Equal("on", Assert.Single(result.Items).VerifiedState);
    }

    [Fact]
    public async Task OneRadioSucceedsAndOneIsDisabled_IsPartial()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("working", BluetoothRadioPower.Off));
        controller.Radios.Add(Radio("held", BluetoothRadioPower.Disabled));
        var handler = new BluetoothActionHandler(controller);

        var result = await handler.ExecuteAsync(
            Context(BluetoothActionHandler.OnActionId),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(ActionStatus.Failed, result.Items[1].Status);
    }

    [Fact]
    public async Task AnUnknownActionId_IsRefusedByThisMechanism()
    {
        var handler = new BluetoothActionHandler(new FakeRadioController());

        var result = await handler.ExecuteAsync(Context("bluetooth.sideways"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("radio-state", result.Message);
    }

    [Fact]
    public void Provider_IsCreatedAndRegistersTheThreeRadioActions()
    {
        var providers = DefaultHandlerProviders.Create();
        try
        {
            var provider = Assert.Single(providers.OfType<BluetoothActionHandlerProvider>());

            var registry = new ActionHandlerRegistry();
            provider.RegisterHandlers(registry, ConfigBootstrapper.CreateDefault());

            Assert.True(registry.TryResolve(BluetoothActionHandler.OffActionId, out _));
            Assert.True(registry.TryResolve(BluetoothActionHandler.OnActionId, out _));
            Assert.True(registry.TryResolve(BluetoothActionHandler.ToggleActionId, out _));
        }
        finally
        {
            foreach (var p in providers)
            {
                (p as IDisposable)?.Dispose();
            }
        }
    }

    private sealed class FakeRadioController : IBluetoothRadioController
    {
        public List<BluetoothRadio> Radios { get; } = [];

        public int SetCalls { get; private set; }

        public BluetoothRadioSetResult? Refusal { get; init; }

        public bool AcceptButIgnoreWrites { get; init; }

        public ValueTask<IReadOnlyList<BluetoothRadio>> EnumerateAsync(
            CancellationToken cancellationToken) =>
            new(Radios.ToList());

        public ValueTask<BluetoothRadioSetResult> SetPowerAsync(
            string id,
            BluetoothRadioPower target,
            CancellationToken cancellationToken)
        {
            SetCalls++;

            if (Refusal is not null)
            {
                return new(Refusal);
            }

            if (!AcceptButIgnoreWrites)
            {
                var index = Radios.FindIndex(radio => radio.Id == id);
                if (index >= 0)
                {
                    Radios[index] = Radios[index] with { Power = target };
                }
            }

            return new(BluetoothRadioSetResult.Ok());
        }

        public ValueTask<BluetoothRadioPower> ReadPowerAsync(
            string id,
            CancellationToken cancellationToken)
        {
            var radio = Radios.FirstOrDefault(item => item.Id == id);
            return new(radio?.Power ?? BluetoothRadioPower.Unknown);
        }

        public ValueTask<BluetoothRadioPower> WaitForPowerAsync(
            string id,
            BluetoothRadioPower expected,
            CancellationToken cancellationToken) =>
            ReadPowerAsync(id, cancellationToken);
    }
}
