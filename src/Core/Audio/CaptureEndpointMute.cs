namespace DeviceControl.Core.Audio;

public sealed class CaptureEndpointMute
{
    public static readonly TimeSpan DefaultVerifyTimeout = TimeSpan.FromMilliseconds(1000);

    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(50);

    public static readonly TimeSpan DefaultReissueAfter = TimeSpan.FromMilliseconds(250);

    public static CaptureEndpointMute Default { get; } = new();

    private readonly TimeSpan _verifyTimeout;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _reissueAfter;
    private readonly Action<TimeSpan> _wait;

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

public sealed record CaptureEndpointMuteResult
{
    public required bool Verified { get; init; }

    public bool? PriorState { get; init; }

    public bool? ReadBack { get; init; }

    public bool Changed { get; init; }

    public bool Reissued { get; init; }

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
