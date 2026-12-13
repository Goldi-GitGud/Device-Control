using DeviceControl.Core.Audio;
using DeviceControl.Core.State;
using DeviceControl.Windows.Audio;

namespace DeviceControl.Service.Windows.Recovery;

public sealed class MicMechanismRestorer : IMechanismRestorer
{
    public const string UnknownPriorState = "unknown-mic-prior-state";

    public const string NoActiveEndpoint = "no-active-capture-endpoint";

    private readonly ICaptureEndpointSource _source;
    private readonly CaptureEndpointMute _mute;

    public MicMechanismRestorer(
        ICaptureEndpointSource? source = null,
        CaptureEndpointMute? mute = null)
    {
        _source = source ?? new CoreAudioCaptureEndpointSource();
        _mute = mute ?? CaptureEndpointMute.Default;
    }

    public string Mechanism => StateVocabulary.Mic;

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
