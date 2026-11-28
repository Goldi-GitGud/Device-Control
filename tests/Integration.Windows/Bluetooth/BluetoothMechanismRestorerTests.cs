using DeviceControl.Service.Windows.Actions.Bluetooth;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Service.Windows.State;
using Xunit;

namespace DeviceControl.Integration.Windows.Bluetooth;

/// <summary>
/// The service-side radio undo (decision 10): the record names the prior radio state, every
/// radio is put back, and only a verified readback removes the entry.
/// </summary>
public sealed class BluetoothMechanismRestorerTests
{
    private static StateMechanismEntry Entry(string priorState = StateVocabulary.On) =>
        new()
        {
            Mechanism = StateVocabulary.Bluetooth,
            PriorState = priorState,
            ActionId = "bluetooth.off",
        };

    private static BluetoothRadio Radio(string id, BluetoothRadioPower power) =>
        new() { Id = id, Name = id, Power = power };

    [Fact]
    public async Task On_TurnsTheRadioOnAndVerifiesIt()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.Off));
        var restorer = new BluetoothMechanismRestorer(controller);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Restored, attempt.Kind);
        Assert.Equal(BluetoothRadioPower.On, controller.Radios[0].Power);
        Assert.Equal(1, controller.SetCalls);
    }

    [Fact]
    public async Task Off_TurnsTheRadioOffAndVerifiesIt()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.On));
        var restorer = new BluetoothMechanismRestorer(controller);

        var attempt = await restorer.RestoreAsync(
            Entry(StateVocabulary.Off),
            CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Restored, attempt.Kind);
        Assert.Equal(BluetoothRadioPower.Off, controller.Radios[0].Power);
    }

    [Fact]
    public async Task AlreadyInThePriorState_ReportsAlreadyRestoredAndDoesNotWrite()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.On));
        var restorer = new BluetoothMechanismRestorer(controller);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.AlreadyRestored, attempt.Kind);
        Assert.Equal(0, controller.SetCalls);
    }

    [Fact]
    public async Task DisabledRadio_OffIsAlreadySatisfiedAndTheEntryIsDropped()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.Disabled));
        var restorer = new BluetoothMechanismRestorer(controller);

        var attempt = await restorer.RestoreAsync(
            Entry(StateVocabulary.Off),
            CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.AlreadyRestored, attempt.Kind);
        Assert.Equal(0, controller.SetCalls);
    }

    [Fact]
    public async Task DisabledRadio_CannotBeTurnedOnAndKeepingTheRecordIsHonest()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.Disabled));
        var restorer = new BluetoothMechanismRestorer(controller);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Failed, attempt.Kind);
        Assert.Equal(0, controller.SetCalls);
        Assert.Contains("disabled", attempt.Detail);
    }

    [Fact]
    public async Task UnknownRadioState_FailsInsteadOfGuessing()
    {
        var controller = new FakeRadioController();
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.Unknown));
        var restorer = new BluetoothMechanismRestorer(controller);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Failed, attempt.Kind);
        Assert.Equal(0, controller.SetCalls);
    }

    [Fact]
    public async Task NoRadio_DropsTheRecordBecauseTheTargetIsGone()
    {
        var restorer = new BluetoothMechanismRestorer(new FakeRadioController());

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Skipped, attempt.Kind);
        Assert.False(attempt.KeepEntry);
        Assert.Equal(BluetoothMechanismRestorer.NoRadio, attempt.Detail);
    }

    [Fact]
    public async Task UnknownPriorState_IsSkippedAndKept()
    {
        var restorer = new BluetoothMechanismRestorer(new FakeRadioController());

        var attempt = await restorer.RestoreAsync(Entry("sideways"), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Skipped, attempt.Kind);
        Assert.True(attempt.KeepEntry);
        Assert.StartsWith(BluetoothMechanismRestorer.UnknownPriorState, attempt.Detail);
    }

    [Fact]
    public async Task RefusedWrite_IsReportedWithItsReason()
    {
        var controller = new FakeRadioController
        {
            Refusal = BluetoothRadioSetResult.Refused("access denied by policy"),
        };
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.Off));
        var restorer = new BluetoothMechanismRestorer(controller);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Failed, attempt.Kind);
        Assert.Contains("access denied by policy", attempt.Detail);
    }

    [Fact]
    public async Task ReadbackThatDoesNotMove_FailsAndKeepsTheRecord()
    {
        var controller = new FakeRadioController { AcceptButIgnoreWrites = true };
        controller.Radios.Add(Radio("Bluetooth", BluetoothRadioPower.Off));
        var restorer = new BluetoothMechanismRestorer(controller);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Failed, attempt.Kind);
        Assert.Contains("readback reported off", attempt.Detail);
    }

    [Fact]
    public async Task EnumerationFailure_IsReportedAsAFailedAttempt()
    {
        var controller = new FakeRadioController { ThrowOnEnumerate = true };
        var restorer = new BluetoothMechanismRestorer(controller);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Failed, attempt.Kind);
        Assert.Contains("could not enumerate", attempt.Detail);
    }

    private sealed class FakeRadioController : IBluetoothRadioController
    {
        public List<BluetoothRadio> Radios { get; } = [];

        public int SetCalls { get; private set; }

        public BluetoothRadioSetResult? Refusal { get; init; }

        public bool AcceptButIgnoreWrites { get; init; }

        public bool ThrowOnEnumerate { get; init; }

        public ValueTask<IReadOnlyList<BluetoothRadio>> EnumerateAsync(
            CancellationToken cancellationToken)
        {
            if (ThrowOnEnumerate)
            {
                throw new InvalidOperationException("the radio service is not running");
            }

            return new(Radios.ToList());
        }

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
