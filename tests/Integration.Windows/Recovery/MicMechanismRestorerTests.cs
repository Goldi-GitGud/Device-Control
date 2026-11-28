using DeviceControl.Core.Audio;
using DeviceControl.Integration.Windows.Mic;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Service.Windows.State;
using Xunit;

namespace DeviceControl.Integration.Windows.Recovery;

/// <summary>
/// The service-side microphone undo (decision 10): every active endpoint is put back, read back,
/// and only then is the entry allowed to leave the state file.
/// </summary>
public sealed class MicMechanismRestorerTests
{
    /// <summary>
    /// The default test helper: no real waiting, one immediate readback. The test below that
    /// exercises the wait builds its own <see cref="CaptureEndpointMute"/> with short timings.
    /// </summary>
    private static readonly CaptureEndpointMute NoWait = new(
        verifyTimeout: TimeSpan.Zero,
        pollInterval: TimeSpan.FromMilliseconds(1),
        reissueAfter: TimeSpan.Zero,
        wait: _ => { });

    private static StateMechanismEntry Entry(string priorState = StateVocabulary.Unmuted) =>
        new()
        {
            Mechanism = StateVocabulary.Mic,
            PriorState = priorState,
            ActionId = "mic.off",
        };

    [Fact]
    public async Task Unmuted_OpensEveryMutedEndpointAndDisposesTheHandles()
    {
        var source = new FakeCaptureEndpointSource();
        source.Endpoints.Add(new FakeCaptureEndpoint("left", muted: true));
        source.Endpoints.Add(new FakeCaptureEndpoint("right", muted: false));
        var restorer = new MicMechanismRestorer(source, NoWait);
        var entry = Entry();

        var attempt = await restorer.RestoreAsync(entry, CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Restored, attempt.Kind);
        Assert.False(source.Endpoints[0].IsMuted);
        Assert.False(source.Endpoints[1].IsMuted);
        Assert.All(source.Endpoints, endpoint => Assert.Equal(1, endpoint.DisposeCount));
    }

    [Fact]
    public async Task Muted_PutsTheMuteBack()
    {
        var source = new FakeCaptureEndpointSource();
        source.Endpoints.Add(new FakeCaptureEndpoint("mic", muted: false));
        var restorer = new MicMechanismRestorer(source, NoWait);

        var attempt = await restorer.RestoreAsync(Entry(StateVocabulary.Muted), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Restored, attempt.Kind);
        Assert.True(source.Endpoints[0].IsMuted);
    }

    [Fact]
    public async Task AlreadyInThePriorState_ReportsAlreadyRestored()
    {
        var source = new FakeCaptureEndpointSource();
        source.Endpoints.Add(new FakeCaptureEndpoint("mic", muted: false));
        var restorer = new MicMechanismRestorer(source, NoWait);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.AlreadyRestored, attempt.Kind);
        Assert.Equal(0, source.Endpoints[0].SetCalls);
    }

    [Fact]
    public async Task NoActiveEndpoint_DropsTheRecordBecauseTheTargetIsGone()
    {
        var restorer = new MicMechanismRestorer(new FakeCaptureEndpointSource(), NoWait);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Skipped, attempt.Kind);
        Assert.False(attempt.KeepEntry);
        Assert.Contains(MicMechanismRestorer.NoActiveEndpoint, attempt.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnknownPriorState_IsSkippedAndKept()
    {
        var source = new FakeCaptureEndpointSource();
        source.Endpoints.Add(new FakeCaptureEndpoint("mic", muted: true));
        var restorer = new MicMechanismRestorer(source, NoWait);

        var attempt = await restorer.RestoreAsync(Entry("open"), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Skipped, attempt.Kind);
        Assert.True(attempt.KeepEntry);
        Assert.Equal(0, source.Endpoints[0].SetCalls);
        Assert.Contains(MicMechanismRestorer.UnknownPriorState, attempt.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARejectedSet_IsAFailureAndKeepsTheRecord()
    {
        var source = new FakeCaptureEndpointSource();
        var endpoint = new FakeCaptureEndpoint("mic", muted: true) { FailSet = true };
        source.Endpoints.Add(endpoint);
        var restorer = new MicMechanismRestorer(source, NoWait);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Failed, attempt.Kind);
        Assert.True(attempt.KeepEntry);
        Assert.Contains("mic", attempt.Detail, StringComparison.Ordinal);
        Assert.Equal(1, endpoint.DisposeCount);
    }

    [Fact]
    public async Task AReadbackThatDoesNotMatch_IsAFailureAndKeepsTheRecord()
    {
        var source = new FakeCaptureEndpointSource();
        source.Endpoints.Add(new FakeCaptureEndpoint("mic", muted: true) { IgnoreSet = true });
        var restorer = new MicMechanismRestorer(source, NoWait);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Failed, attempt.Kind);
        Assert.Contains("read back", attempt.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALaggingReadback_IsRestoredInsteadOfFailedAndRetriedLater()
    {
        // The 19:47 UTC failure: SetMute applied, the immediate read returned the old value, and
        // the service recorded a failure that only cleared on the 30 s retry.
        var source = new FakeCaptureEndpointSource();
        var lagging = new FakeCaptureEndpoint("bt-hands-free", muted: true) { StaleReadsAfterSet = 3 };
        source.Endpoints.Add(lagging);
        var restorer = new MicMechanismRestorer(
            source,
            new CaptureEndpointMute(
                verifyTimeout: TimeSpan.FromMilliseconds(500),
                pollInterval: TimeSpan.FromMilliseconds(5)));

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Restored, attempt.Kind);
        Assert.False(lagging.IsMuted);
        Assert.Equal(1, lagging.SetCalls);
        Assert.Contains("changed 1", attempt.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEndpointScanThatThrows_IsAFailureAndKeepsTheRecord()
    {
        var source = new FakeCaptureEndpointSource { FailScan = true };
        var restorer = new MicMechanismRestorer(source, NoWait);

        var attempt = await restorer.RestoreAsync(Entry(), CancellationToken.None);

        Assert.Equal(RestoreAttemptKind.Failed, attempt.Kind);
        Assert.True(attempt.KeepEntry);
        Assert.Contains("audio service unavailable", attempt.Detail, StringComparison.Ordinal);
    }
}
