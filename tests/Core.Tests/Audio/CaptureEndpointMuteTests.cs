using DeviceControl.Core.Audio;
using Xunit;

namespace DeviceControl.Core.Tests.Audio;

/// <summary>
/// The set-and-verify contract shared by the app's mic action, its off-state guard, and the
/// service's restorer: a lagging readback is waited for, a request that never becomes visible is
/// reported as unverified, and no failure is ever dressed up as success.
/// </summary>
public sealed class CaptureEndpointMuteTests
{
    [Fact]
    public void EndpointAlreadyInTheRequestedState_IsVerifiedWithoutAWriteOrAWait()
    {
        var endpoint = new ScriptedEndpoint("ep", muted: true);
        var waits = new List<TimeSpan>();

        var outcome = Mute(waits, TimeSpan.Zero).Apply(endpoint, targetMuted: true);

        Assert.True(outcome.Verified);
        Assert.False(outcome.Changed);
        Assert.Equal(0, endpoint.SetCalls);
        Assert.Empty(waits);
        Assert.True(outcome.PriorState);
        Assert.True(outcome.ReadBack);
        Assert.Null(outcome.Failure);
    }

    [Fact]
    public void EndpointThatReportsTheNewStateImmediately_IsVerifiedWithoutAWait()
    {
        var endpoint = new ScriptedEndpoint("ep", muted: false);
        var waits = new List<TimeSpan>();

        var outcome = Mute(waits, TimeSpan.Zero).Apply(endpoint, targetMuted: true);

        Assert.True(outcome.Verified);
        Assert.True(outcome.Changed);
        Assert.True(endpoint.IsMuted);
        Assert.Equal(1, endpoint.SetCalls);
        Assert.Empty(waits);
        Assert.False(outcome.PriorState);
        Assert.True(outcome.ReadBack);
    }

    [Fact]
    public void ALaggingReadback_IsWaitedForInsteadOfReportedAsAFailure()
    {
        var endpoint = new ScriptedEndpoint("ep-bt", muted: false) { StaleReadsAfterSet = 3 };
        var waits = new List<TimeSpan>();

        var outcome = Mute(waits, TimeSpan.FromMilliseconds(250)).Apply(endpoint, targetMuted: true);

        Assert.True(outcome.Verified);
        Assert.True(outcome.Changed);
        Assert.False(outcome.Reissued);
        Assert.Equal(1, endpoint.SetCalls);
        Assert.Equal(3, waits.Count);
        Assert.True(outcome.ReadBack);
        Assert.Null(outcome.Failure);
    }

    [Fact]
    public void AWriteThatIsNotVisibleInTime_IsRepeatedOnce()
    {
        var endpoint = new ScriptedEndpoint("ep", muted: false) { IgnoreFirstSet = true };

        var outcome = Mute(waits: null, TimeSpan.FromMilliseconds(200), reissueAfter: TimeSpan.FromMilliseconds(20))
            .Apply(endpoint, targetMuted: true);

        Assert.True(outcome.Verified);
        Assert.True(outcome.Reissued);
        Assert.Equal(2, endpoint.SetCalls);
        Assert.True(endpoint.IsMuted);
    }

    [Fact]
    public void ARequestThatNeverBecomesVisible_IsUnverifiedAndBounded()
    {
        var endpoint = new ScriptedEndpoint("ep", muted: false) { IgnoreSet = true };
        var waits = new List<TimeSpan>();

        var outcome = Mute(waits, TimeSpan.FromMilliseconds(50), reissueAfter: TimeSpan.FromMilliseconds(20))
            .Apply(endpoint, targetMuted: true);

        Assert.False(outcome.Verified);
        Assert.True(outcome.Reissued);
        Assert.Equal(2, endpoint.SetCalls);
        Assert.False(outcome.ReadBack);
        Assert.False(outcome.PriorState);
        Assert.True(waits.Sum(wait => wait.Ticks) <= TimeSpan.FromMilliseconds(50).Ticks);
        Assert.Contains("requested muted, read back unmuted", outcome.Failure!, StringComparison.Ordinal);
        Assert.Contains("after 50 ms", outcome.Failure!, StringComparison.Ordinal);
        Assert.Contains("repeated once", outcome.Failure!, StringComparison.Ordinal);
    }

    [Fact]
    public void ARejectedWrite_IsUnverifiedWithTheExceptionAndStillReportsThePriorState()
    {
        var endpoint = new ScriptedEndpoint("ep", muted: false) { FailSet = true };

        var outcome = Mute(new List<TimeSpan>(), TimeSpan.Zero).Apply(endpoint, targetMuted: true);

        Assert.False(outcome.Verified);
        Assert.True(outcome.Changed);
        Assert.False(endpoint.IsMuted);
        Assert.False(outcome.PriorState);
        Assert.Null(outcome.ReadBack);
        Assert.Contains("SetMute access denied", outcome.Failure!, StringComparison.Ordinal);
    }

    [Fact]
    public void ARejectedRead_IsUnverifiedAndDoesNotGuessTheState()
    {
        var endpoint = new ScriptedEndpoint("ep", muted: false) { FailRead = true };

        var outcome = Mute(new List<TimeSpan>(), TimeSpan.Zero).Apply(endpoint, targetMuted: true);

        Assert.False(outcome.Verified);
        Assert.Null(outcome.PriorState);
        Assert.Null(outcome.ReadBack);
        Assert.False(outcome.Changed);
        Assert.Contains("GetMute failed", outcome.Failure!, StringComparison.Ordinal);
    }

    [Fact]
    public void Unmute_UsesTheSameWaitAndReadback()
    {
        var endpoint = new ScriptedEndpoint("ep", muted: true) { StaleReadsAfterSet = 2 };
        var waits = new List<TimeSpan>();

        var outcome = Mute(waits, TimeSpan.FromMilliseconds(250)).Apply(endpoint, targetMuted: false);

        Assert.True(outcome.Verified);
        Assert.True(outcome.Changed);
        Assert.True(outcome.PriorState);
        Assert.False(outcome.ReadBack);
        Assert.False(endpoint.IsMuted);
        Assert.Equal(2, waits.Count);
    }

    [Fact]
    public void AZeroTimeout_ReadsOnceAndNeverWaits()
    {
        var endpoint = new ScriptedEndpoint("ep", muted: false) { IgnoreSet = true };
        var waits = new List<TimeSpan>();

        var outcome = Mute(waits, TimeSpan.Zero).Apply(endpoint, targetMuted: true);

        Assert.False(outcome.Verified);
        Assert.Empty(waits);
        Assert.Equal(1, endpoint.SetCalls);
        Assert.Equal("requested muted, read back unmuted", outcome.Failure);
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(100, 0)]
    [InlineData(100, -5)]
    public void InvalidTimings_AreRejected(int verifyTimeoutMs, int pollIntervalMs)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureEndpointMute(
            verifyTimeout: TimeSpan.FromMilliseconds(verifyTimeoutMs),
            pollInterval: TimeSpan.FromMilliseconds(pollIntervalMs)));
    }

    [Fact]
    public void DefaultTimings_AreTheOneSecondContractTheCallersDocument()
    {
        Assert.Equal(TimeSpan.FromMilliseconds(1000), CaptureEndpointMute.DefaultVerifyTimeout);
        Assert.Equal(TimeSpan.FromMilliseconds(50), CaptureEndpointMute.DefaultPollInterval);
        Assert.Equal(TimeSpan.FromMilliseconds(250), CaptureEndpointMute.DefaultReissueAfter);
    }

    private static CaptureEndpointMute Mute(
        List<TimeSpan>? waits,
        TimeSpan verifyTimeout,
        TimeSpan? reissueAfter = null) => new(
            verifyTimeout: verifyTimeout,
            pollInterval: TimeSpan.FromMilliseconds(10),
            reissueAfter: reissueAfter ?? CaptureEndpointMute.DefaultReissueAfter,
            wait: waits is null ? _ => { } : waits.Add);

    /// <summary>
    /// One endpoint whose lag and failures the test controls. A write records the target and keeps
    /// reporting the old value for <see cref="StaleReadsAfterSet"/> reads, which is exactly what the
    /// Bluetooth hands-free endpoint did on the reference host.
    /// </summary>
    private sealed class ScriptedEndpoint : ICaptureEndpoint
    {
        private bool muted;
        private bool pending;
        private bool hasPending;
        private int staleReadsLeft;

        public ScriptedEndpoint(string id, bool muted)
        {
            Id = id;
            this.muted = muted;
        }

        public string Id { get; }

        public bool FailRead { get; set; }

        public bool FailSet { get; set; }

        public bool IgnoreSet { get; set; }

        public bool IgnoreFirstSet { get; set; }

        public int StaleReadsAfterSet { get; set; }

        public int SetCalls { get; private set; }

        public bool IsMuted
        {
            get
            {
                if (FailRead)
                {
                    throw new InvalidOperationException("GetMute failed");
                }

                if (staleReadsLeft > 0)
                {
                    staleReadsLeft--;
                    return muted;
                }

                if (hasPending)
                {
                    muted = pending;
                    hasPending = false;
                }

                return muted;
            }
        }

        public void SetMuted(bool value)
        {
            SetCalls++;
            if (FailSet)
            {
                throw new InvalidOperationException("SetMute access denied");
            }

            if (IgnoreSet || (IgnoreFirstSet && SetCalls == 1))
            {
                return;
            }

            pending = value;
            hasPending = true;
            staleReadsLeft = StaleReadsAfterSet;
        }

        public void Dispose()
        {
        }
    }
}
