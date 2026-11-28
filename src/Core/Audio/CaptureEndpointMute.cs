namespace DeviceControl.Core.Audio;

/// <summary>
/// Applies one capture-endpoint mute state and proves it with a bounded readback wait.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a single readback is not enough.</b> Some endpoints accept <c>SetMute</c> before the new
/// value is visible to <c>GetMute</c>. The reference host's Bluetooth hands-free endpoint did
/// exactly that: the M0 spike recorded a lagging headset readback, and during M2-6 the immediate
/// read returned the old value after a mute that had in fact taken effect. The app then reported
/// a partial failure it did not have, and the service's first restore looked failed and only
/// succeeded on the 30 s retry.
/// </para>
/// <para>
/// <b>Bounded, never indefinite.</b> After the write the state is read immediately and then every
/// <see cref="DefaultPollInterval"/> until <see cref="DefaultVerifyTimeout"/> (one second). If the
/// endpoint still reports the old value at 250 ms the write is repeated once — cheap, and it
/// covers an endpoint that dropped the first request. Then the wait ends.
/// </para>
/// <para>
/// <b>Unverified is not success.</b> The result is verified only when a readback returned the
/// requested state. Anything else is returned as unverified with the reason, so every caller
/// (hotkey, off-state guard, service restorer) reports the same honest outcome instead of each
/// inventing its own retry and its own lie.
/// </para>
/// <para>
/// The default wait blocks the calling thread for at most the verify timeout. That is acceptable
/// for a hotkey (the dispatcher allows a mechanism ten seconds) and irrelevant for the service's
/// retry loop, and it keeps the helper free of timers, tasks, and cancellation plumbing that would
/// have to be torn down on every call.
/// </para>
/// </remarks>
public sealed class CaptureEndpointMute
{
    /// <summary>Total time one endpoint is given to report the requested state: one second.</summary>
    public static readonly TimeSpan DefaultVerifyTimeout = TimeSpan.FromMilliseconds(1000);

    /// <summary>Gap between readbacks while waiting for the endpoint: 50 milliseconds.</summary>
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>When the write is repeated if the endpoint still reports the old state: 250 ms.</summary>
    public static readonly TimeSpan DefaultReissueAfter = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// A helper with the default timings. It holds no per-call state, so one shared instance is
    /// enough for the app and the service.
    /// </summary>
    public static CaptureEndpointMute Default { get; } = new();

    private readonly TimeSpan _verifyTimeout;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _reissueAfter;
    private readonly Action<TimeSpan> _wait;

    /// <summary>Creates a helper.</summary>
    /// <param name="verifyTimeout">Time one endpoint is given to report the requested state.</param>
    /// <param name="pollInterval">Gap between readbacks. Must be positive.</param>
    /// <param name="reissueAfter">When the write is repeated once, measured from the first write.</param>
    /// <param name="wait">Delay used between readbacks; defaults to <see cref="Thread.Sleep(TimeSpan)"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="verifyTimeout"/> or <paramref name="reissueAfter"/> is negative, or
    /// <paramref name="pollInterval"/> is not positive.
    /// </exception>
    public CaptureEndpointMute(
        TimeSpan? verifyTimeout = null,
        TimeSpan? pollInterval = null,
        TimeSpan? reissueAfter = null,
        Action<TimeSpan>? wait = null)
    {
        _verifyTimeout = verifyTimeout ?? DefaultVerifyTimeout;
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _reissueAfter = reissueAfter ?? DefaultReissueAfter;
        _wait = wait ?? (delay => Thread.Sleep(delay));

        if (_verifyTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(verifyTimeout), _verifyTimeout, "The verify timeout must not be negative.");
        }

        if (_pollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pollInterval), _pollInterval, "The poll interval must be positive.");
        }

        if (_reissueAfter < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(reissueAfter), _reissueAfter, "The reissue threshold must not be negative.");
        }
    }

    /// <summary>
    /// Writes <paramref name="targetMuted"/> to the endpoint when it is not already there, then
    /// reads the state back until it matches or the verify timeout runs out. Never throws for an
    /// endpoint or OS failure: the failure is reported in the result.
    /// </summary>
    /// <exception cref="OperationCanceledException">
    /// The endpoint threw it; cancellation is the caller's business, not a mute failure.
    /// </exception>
    public CaptureEndpointMuteResult Apply(ICaptureEndpoint endpoint, bool targetMuted)
    {
        ArgumentNullException.ThrowIfNull(endpoint);

        bool? prior = null;
        bool? readBack = null;
        var reissued = false;

        try
        {
            prior = endpoint.IsMuted;
            if (prior == targetMuted)
            {
                return CaptureEndpointMuteResult.Already(prior.Value);
            }

            endpoint.SetMuted(targetMuted);

            var waited = TimeSpan.Zero;

            while (true)
            {
                readBack = endpoint.IsMuted;
                if (readBack == targetMuted)
                {
                    return CaptureEndpointMuteResult.Applied(prior.Value, readBack.Value, reissued);
                }

                if (waited >= _verifyTimeout)
                {
                    return CaptureEndpointMuteResult.Unverified(
                        prior,
                        readBack,
                        DescribeMismatch(targetMuted, readBack, waited, reissued),
                        reissued);
                }

                if (!reissued && waited >= _reissueAfter)
                {
                    reissued = true;
                    endpoint.SetMuted(targetMuted);
                }

                var step = _pollInterval;
                var remaining = _verifyTimeout - waited;
                if (step > remaining)
                {
                    step = remaining;
                }

                if (step > TimeSpan.Zero)
                {
                    _wait(step);
                }

                waited += step;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return CaptureEndpointMuteResult.Unverified(
                prior,
                readBack,
                exception.GetType().Name + ": " + exception.Message,
                reissued);
        }
    }

    private static string DescribeMismatch(
        bool targetMuted,
        bool? readBack,
        TimeSpan waited,
        bool reissued)
    {
        var text = "requested " + Word(targetMuted)
            + ", read back " + (readBack is bool observed ? Word(observed) : "no state");

        if (waited > TimeSpan.Zero)
        {
            text += " after " + (long)waited.TotalMilliseconds + " ms";
        }

        if (reissued)
        {
            text += " (write repeated once)";
        }

        return text;
    }

    private static string Word(bool muted) => muted ? "muted" : "unmuted";
}

/// <summary>
/// What one <see cref="CaptureEndpointMute.Apply"/> pass found.
/// </summary>
public sealed record CaptureEndpointMuteResult
{
    /// <summary>True only when a readback returned the requested state.</summary>
    public required bool Verified { get; init; }

    /// <summary>The state read before the change, or null when it could not be read.</summary>
    public bool? PriorState { get; init; }

    /// <summary>The last state read after the change, or null when no read succeeded.</summary>
    public bool? ReadBack { get; init; }

    /// <summary>True when a write was issued; for a verified result, that is what changed the state.</summary>
    public bool Changed { get; init; }

    /// <summary>True when the write had to be repeated once for the readback to agree.</summary>
    public bool Reissued { get; init; }

    /// <summary>Why the request is unverified: a mismatch after the wait, or the exception text.</summary>
    public string? Failure { get; init; }

    internal static CaptureEndpointMuteResult Already(bool state) => new()
    {
        Verified = true,
        PriorState = state,
        ReadBack = state,
    };

    internal static CaptureEndpointMuteResult Applied(bool prior, bool readBack, bool reissued) => new()
    {
        Verified = true,
        PriorState = prior,
        ReadBack = readBack,
        Changed = true,
        Reissued = reissued,
    };

    internal static CaptureEndpointMuteResult Unverified(
        bool? prior,
        bool? readBack,
        string failure,
        bool reissued) => new()
    {
        Verified = false,
        PriorState = prior,
        ReadBack = readBack,
        Changed = prior is not null,
        Reissued = reissued,
        Failure = failure,
    };
}
