using DeviceControl.Service.Windows.Actions.Bluetooth;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Recovery;

/// <summary>
/// Puts the Bluetooth radio back: the service-side half of decision 10.
/// </summary>
/// <remarks>
/// <para>
/// The app performs the cut (decision 7); this restorer performs the undo. The M3-2 gate proved
/// that the same WinRT radio API works from LocalSystem in session 0, so the two sides cannot
/// disagree about which mechanism they changed.
/// </para>
/// <para>
/// <b>Every radio, then readback.</b> The record is aggregate: <c>on</c> means at least one radio
/// was on before the cut, so every radio is put back on. An accepted write is not success; the
/// radio must read back as the requested state. A radio that still disagrees leaves the entry
/// recorded and the pass reports <see cref="RestoreAttemptKind.Failed"/>.
/// </para>
/// <para>
/// <b>No radio is not a failure.</b> If no Bluetooth radio is present, the target the record
/// guarded is gone, so the entry is dropped instead of being retried forever. A radio held off by
/// a hardware or policy switch is different: the record is kept, because this build could not
/// put it back.
/// </para>
/// </remarks>
public sealed class BluetoothMechanismRestorer : IMechanismRestorer
{
    /// <summary>Reason reported when the recorded prior state is not a radio value this build knows.</summary>
    public const string UnknownPriorState = "unknown-bluetooth-prior-state";

    /// <summary>Reason reported when the platform reports no Bluetooth radio.</summary>
    public const string NoRadio = "no-bluetooth-radio";

    private readonly IBluetoothRadioController _controller;

    /// <summary>Creates the restorer.</summary>
    /// <param name="controller">Radio operations; defaults to the real WinRT implementation.</param>
    public BluetoothMechanismRestorer(IBluetoothRadioController? controller = null)
    {
        _controller = controller ?? new WindowsBluetoothRadioController();
    }

    /// <inheritdoc />
    public string Mechanism => StateVocabulary.Bluetooth;

    /// <inheritdoc />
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
