using DeviceControl.Core.Audio;
using DeviceControl.Service.Windows.State;

namespace DeviceControl.Service.Windows.Recovery;

/// <summary>
/// Puts the microphone endpoint mute back: the service-side half of decision 10.
/// </summary>
/// <remarks>
/// <para>
/// The app performs the cut (decision 7); this restorer performs the undo. It uses the same
/// hand-written Core Audio interop the app proved on real hardware, so the two paths cannot
/// disagree about which property they changed.
/// </para>
/// <para>
/// <b>Every active endpoint, then readback.</b> The record is aggregate: <c>unmuted</c> means
/// the user's microphone was open before the cut, so every active capture endpoint is opened
/// again. The readback waits for an endpoint that reports the new state late, exactly as the app
/// does (<see cref="CaptureEndpointMute"/>). An endpoint that still cannot be changed leaves the
/// entry recorded and the pass reports <see cref="RestoreAttemptKind.Failed"/>; nothing claims
/// success it did not verify.
/// </para>
/// <para>
/// <b>No endpoint is not a failure.</b> If nothing is plugged in, the record has nothing to act
/// on and is dropped: the target it guarded is gone, exactly like a missing device. Leaving it
/// would make a future restore open a microphone the user never had.
/// </para>
/// </remarks>
public sealed class MicMechanismRestorer : IMechanismRestorer
{
    /// <summary>Reason reported when the recorded prior state is not a mute value this build knows.</summary>
    public const string UnknownPriorState = "unknown-mic-prior-state";

    /// <summary>Reason reported when no active capture endpoint exists.</summary>
    public const string NoActiveEndpoint = "no-active-capture-endpoint";

    private readonly ICaptureEndpointSource _source;
    private readonly CaptureEndpointMute _mute;

    /// <summary>Creates the restorer.</summary>
    /// <param name="source">Endpoint source; defaults to the real Core Audio implementation.</param>
    /// <param name="mute">
    /// Set-and-verify helper; defaults to the same one-second bounded wait the app uses. Tests
    /// pass a zero-timeout instance to skip the wait.
    /// </param>
    public MicMechanismRestorer(
        ICaptureEndpointSource? source = null,
        CaptureEndpointMute? mute = null)
    {
        _source = source ?? new CoreAudioCaptureEndpointSource();
        _mute = mute ?? CaptureEndpointMute.Default;
    }

    /// <inheritdoc />
    public string Mechanism => StateVocabulary.Mic;

    /// <inheritdoc />
    public ValueTask<RestoreAttempt> RestoreAsync(
        StateMechanismEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        cancellationToken.ThrowIfCancellationRequested();

        bool targetMuted;
        if (string.Equals(entry.PriorState, StateVocabulary.Unmuted, StringComparison.Ordinal))
        {
            targetMuted = false;
        }
        else if (string.Equals(entry.PriorState, StateVocabulary.Muted, StringComparison.Ordinal))
        {
            targetMuted = true;
        }
        else
        {
            return ValueTask.FromResult(RestoreAttempt.Skipped(
                UnknownPriorState + ":" + entry.PriorState,
                keepEntry: true));
        }

        IReadOnlyList<ICaptureEndpoint> endpoints;
        try
        {
            endpoints = _source.GetActiveCaptureEndpoints();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ValueTask.FromResult(RestoreAttempt.Failed(
                "could not enumerate capture endpoints: " + exception.GetType().Name + ": "
                    + exception.Message));
        }

        try
        {
            if (endpoints.Count == 0)
            {
                return ValueTask.FromResult(RestoreAttempt.Skipped(
                    NoActiveEndpoint,
                    keepEntry: false));
            }

            var changed = 0;
            var failures = new List<string>();
            foreach (var endpoint in endpoints)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var outcome = _mute.Apply(endpoint, targetMuted);
                if (!outcome.Verified)
                {
                    failures.Add(endpoint.Id + ": " + outcome.Failure);
                    continue;
                }

                if (outcome.Changed)
                {
                    changed++;
                }
            }

            if (failures.Count > 0)
            {
                return ValueTask.FromResult(RestoreAttempt.Failed(
                    string.Join("; ", failures)));
            }

            var detail = (targetMuted ? "muted" : "unmuted") + " " + endpoints.Count
                + " endpoint(s), changed " + changed + ".";
            return ValueTask.FromResult(changed == 0
                ? RestoreAttempt.AlreadyRestored(detail)
                : RestoreAttempt.Restored(detail));
        }
        finally
        {
            foreach (var endpoint in endpoints)
            {
                endpoint.Dispose();
            }
        }
    }
}
