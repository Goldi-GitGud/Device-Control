using DeviceControl.Service.Windows.Actions.Bluetooth;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Recovery;

public sealed class BluetoothMechanismRestorer : IMechanismRestorer
{
    public const string UnknownPriorState = "unknown-bluetooth-prior-state";

    public const string NoRadio = "no-bluetooth-radio";

    private readonly IBluetoothRadioController _controller;

    public BluetoothMechanismRestorer(IBluetoothRadioController? controller = null)
    {
        _controller = controller ?? new WindowsBluetoothRadioController();
    }

    public string Mechanism => StateVocabulary.Bluetooth;

    public async ValueTask<RestoreAttempt> RestoreAsync(
        StateMechanismEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();

        bool targetOn;
        if (string.Equals(entry.PriorState, StateVocabulary.On, StringComparison.Ordinal))
        {
            targetOn = true;
        }
        else if (string.Equals(entry.PriorState, StateVocabulary.Off, StringComparison.Ordinal))
        {
            targetOn = false;
        }
        else
        {
            return RestoreAttempt.Skipped(
                UnknownPriorState + ":" + entry.PriorState,
                keepEntry: true);
        }

        IReadOnlyList<BluetoothRadio> radios;
        try
        {
            radios = await _controller.EnumerateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return RestoreAttempt.Failed(
                "could not enumerate bluetooth radios: " + exception.GetType().Name + ": "
                    + exception.Message);
        }

        if (radios.Count == 0)
        {
            return RestoreAttempt.Skipped(NoRadio, keepEntry: false);
        }

        var changed = 0;
        var failures = new List<string>();
        foreach (var radio in radios)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (radio.Power == BluetoothRadioPower.Disabled)
            {
                // Off was already true in the only sense that matters (it does not radiate);
                // on cannot be honoured and must not be retried as if a write would help.
                if (targetOn)
                {
                    failures.Add(radio.Id + ": disabled by hardware or policy");
                }

                continue;
            }

            if (radio.Power == BluetoothRadioPower.Unknown)
            {
                failures.Add(radio.Id + ": state could not be read");
                continue;
            }

            var target = targetOn ? BluetoothRadioPower.On : BluetoothRadioPower.Off;
            if (radio.Power == target)
            {
                continue;
            }

            BluetoothRadioSetResult set;
            try
            {
                set = await _controller
                    .SetPowerAsync(radio.Id, target, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add(radio.Id + ": " + exception.GetType().Name + ": " + exception.Message);
                continue;
            }

            if (!set.Accepted)
            {
                failures.Add(radio.Id + ": " + (set.Detail ?? "the platform refused the change"));
                continue;
            }

            var observed = await _controller
                .WaitForPowerAsync(radio.Id, target, cancellationToken)
                .ConfigureAwait(false);
            if (observed != target)
            {
                failures.Add(
                    radio.Id + ": readback reported " + BluetoothRadioStates.Describe(observed));
                continue;
            }

            changed++;
        }

        if (failures.Count > 0)
        {
            return RestoreAttempt.Failed(string.Join("; ", failures));
        }

        var detail = (targetOn ? "on" : "off") + " " + radios.Count
            + " radio(s), changed " + changed + ".";
        return changed == 0
            ? RestoreAttempt.AlreadyRestored(detail)
            : RestoreAttempt.Restored(detail);
    }
}
