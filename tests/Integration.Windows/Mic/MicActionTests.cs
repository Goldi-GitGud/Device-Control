using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Audio;
using Xunit;

namespace DeviceControl.Integration.Windows.Mic;

public sealed class MicActionTests
{
    private readonly FakeCaptureEndpointSource source = new();
    private readonly RecordingDiagnostics diagnostics = new();

    [Fact]
    public async Task Off_MutesEveryActiveEndpointAndReadsItBack()
    {
        var first = new FakeCaptureEndpoint("ep-a");
        var second = new FakeCaptureEndpoint("ep-b");
        source.Endpoints.AddRange(new[] { first, second });

        using var handler = NewHandler();
        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.True(first.IsMuted);
        Assert.True(second.IsMuted);
        Assert.Equal("muted 2/2 endpoint(s)", result.VerifiedState);
        Assert.Contains("MIC off (endpoint-mute)", result.Message!, StringComparison.Ordinal);
        Assert.All(result.Items, item => Assert.Equal(ActionStatus.Ok, item.Status));
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(1, second.DisposeCount);
    }

    [Fact]
    public async Task Off_SilencesAnExistingStreamAndANewStream()
    {
        var endpoint = new FakeCaptureEndpoint("ep-a");
        source.Endpoints.Add(endpoint);

        var existing = new FakeCaptureStream(endpoint);
        Assert.False(existing.IsSilenced);

        using var handler = NewHandler();
        await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.True(existing.IsSilenced);

        // Mute is a property of the endpoint, so a stream opened after the cut is silent too.
        var later = new FakeCaptureStream(endpoint);
        Assert.True(later.IsSilenced);

        await handler.ExecuteAsync(MicContexts.For("mic.on"), CancellationToken.None);
        Assert.False(existing.IsSilenced);
        Assert.False(later.IsSilenced);
    }

    [Fact]
    public async Task On_UnmutesEveryEndpointAndReadsItBack()
    {
        var first = new FakeCaptureEndpoint("ep-a", muted: true);
        var second = new FakeCaptureEndpoint("ep-b", muted: true);
        source.Endpoints.AddRange(new[] { first, second });

        using var handler = NewHandler();
        var result = await handler.ExecuteAsync(MicContexts.For("mic.on"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.False(first.IsMuted);
        Assert.False(second.IsMuted);
        Assert.Equal("unmuted 2/2 endpoint(s)", result.VerifiedState);
        Assert.Contains("MIC on (endpoint-mute)", result.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Off_WhenAlreadyMuted_IsIdempotentAndDoesNotRewriteTheEndpoint()
    {
        var endpoint = new FakeCaptureEndpoint("ep-a", muted: true);
        source.Endpoints.Add(endpoint);

        using var handler = NewHandler();
        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(0, endpoint.SetCalls);
        Assert.Equal("already muted", Assert.Single(result.Items).Message);
        Assert.Equal("muted 1/1 endpoint(s)", result.VerifiedState);
    }

    [Fact]
    public async Task Toggle_MutesWhenAnyEndpointIsUnmuted()
    {
        var muted = new FakeCaptureEndpoint("ep-a", muted: true);
        var unmuted = new FakeCaptureEndpoint("ep-b");
        source.Endpoints.AddRange(new[] { muted, unmuted });

        using var handler = NewHandler();
        var result = await handler.ExecuteAsync(MicContexts.For("mic.toggle"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.True(muted.IsMuted);
        Assert.True(unmuted.IsMuted);
        Assert.Contains("MIC off (endpoint-mute)", result.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Toggle_UnmutesWhenEveryEndpointIsMuted()
    {
        var first = new FakeCaptureEndpoint("ep-a", muted: true);
        var second = new FakeCaptureEndpoint("ep-b", muted: true);
        source.Endpoints.AddRange(new[] { first, second });

        using var handler = NewHandler();
        var result = await handler.ExecuteAsync(MicContexts.For("mic.toggle"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.False(first.IsMuted);
        Assert.False(second.IsMuted);
        Assert.Contains("MIC on (endpoint-mute)", result.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Guard_MutesAnEndpointThatAppearsWhileOff()
    {
        var existing = new FakeCaptureEndpoint("ep-a");
        source.Endpoints.Add(existing);

        using var handler = NewHandler(guardInterval: TimeSpan.Zero);
        await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        var pluggedIn = new FakeCaptureEndpoint("ep-later");
        source.Endpoints.Add(pluggedIn);

        handler.RunGuardNow();

        Assert.True(pluggedIn.IsMuted);
        Assert.True(diagnostics.Contains("mic guard: muted new active endpoint ep-later"));
    }

    [Fact]
    public async Task Guard_StopsAfterASuccessfulOn()
    {
        var existing = new FakeCaptureEndpoint("ep-a");
        source.Endpoints.Add(existing);

        using var handler = NewHandler(guardInterval: TimeSpan.Zero);
        await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);
        await handler.ExecuteAsync(MicContexts.For("mic.on"), CancellationToken.None);

        var later = new FakeCaptureEndpoint("ep-later");
        source.Endpoints.Add(later);

        handler.RunGuardNow();

        Assert.False(later.IsMuted);
        Assert.DoesNotContain(
            diagnostics.Messages,
            message => message.Contains("ep-later", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Guard_Timer_MutesANewEndpointWithoutAnotherRequest()
    {
        source.Endpoints.Add(new FakeCaptureEndpoint("ep-a"));

        using var handler = NewHandler(guardInterval: TimeSpan.FromMilliseconds(25));
        await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        var later = new FakeCaptureEndpoint("ep-later");
        source.Endpoints.Add(later);

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (!later.IsMuted && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(later.IsMuted, "the off-state guard timer did not mute the new endpoint");
    }

    [Fact]
    public async Task Guard_ReportsAnEndpointItCannotMute()
    {
        source.Endpoints.Add(new FakeCaptureEndpoint("ep-a"));

        using var handler = NewHandler(guardInterval: TimeSpan.Zero);
        await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        var stubborn = new FakeCaptureEndpoint("ep-stubborn") { FailSet = true };
        source.Endpoints.Add(stubborn);

        handler.RunGuardNow();

        Assert.False(stubborn.IsMuted);
        Assert.True(diagnostics.Contains("could not mute ep-stubborn"));
    }

    [Fact]
    public async Task ALaggingEndpoint_IsVerifiedInsteadOfReportedAsPartial()
    {
        // The M2-6 defect: a Bluetooth hands-free endpoint accepted the mute, then reported the old
        // value for a few reads. The old single-read code called that "1 of 2 endpoint(s) failed"
        // even though the microphone was muted.
        var lagging = new FakeCaptureEndpoint("ep-bt") { StaleReadsAfterSet = 3 };
        var immediate = new FakeCaptureEndpoint("ep-array");
        source.Endpoints.AddRange(new[] { lagging, immediate });

        using var handler = new MicActionHandler(
            source,
            diagnostics.Write,
            TimeSpan.Zero,
            new CaptureEndpointMute(
                verifyTimeout: TimeSpan.FromMilliseconds(500),
                pollInterval: TimeSpan.FromMilliseconds(5)));

        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("muted 2/2 endpoint(s)", result.VerifiedState);
        Assert.Equal("MIC off (endpoint-mute)", result.Message);
        Assert.Null(result.Detail);
        Assert.Equal(1, lagging.SetCalls);
        Assert.True(lagging.IsMuted);
    }

    [Fact]
    public async Task Guard_AcceptsANewEndpointWhoseReadbackLags()
    {
        source.Endpoints.Add(new FakeCaptureEndpoint("ep-a"));

        using var handler = new MicActionHandler(
            source,
            diagnostics.Write,
            TimeSpan.Zero,
            new CaptureEndpointMute(
                verifyTimeout: TimeSpan.FromMilliseconds(500),
                pollInterval: TimeSpan.FromMilliseconds(5)));
        await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        var pluggedIn = new FakeCaptureEndpoint("ep-later") { StaleReadsAfterSet = 2 };
        source.Endpoints.Add(pluggedIn);

        handler.RunGuardNow();

        Assert.True(pluggedIn.IsMuted);
        Assert.True(diagnostics.Contains("mic guard: muted new active endpoint ep-later"));
        Assert.False(diagnostics.Contains("could not mute ep-later"));
    }

    [Fact]
    public async Task ReadbackMismatch_IsReportedAndNeverClaimedAsSuccess()
    {
        var stubborn = new FakeCaptureEndpoint("ep-a") { IgnoreSet = true };
        source.Endpoints.Add(stubborn);

        using var handler = NewHandler();
        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Null(result.VerifiedState);
        Assert.Contains("1 of 1 endpoint(s) failed", result.Message!, StringComparison.Ordinal);
        Assert.Contains("requested muted, read back unmuted", result.Detail!, StringComparison.Ordinal);
        Assert.Equal("unmuted", Assert.Single(result.Items).VerifiedState);
    }

    [Fact]
    public async Task OneEndpointFailing_IsPartialAndTheOtherStillChanges()
    {
        var denied = new FakeCaptureEndpoint("ep-denied") { FailSet = true };
        var working = new FakeCaptureEndpoint("ep-working");
        source.Endpoints.AddRange(new[] { denied, working });

        using var handler = NewHandler();
        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.False(denied.IsMuted);
        Assert.True(working.IsMuted);
        Assert.Equal("muted 1/2 endpoint(s)", result.VerifiedState);
        Assert.Contains("1 of 2 endpoint(s) failed", result.Message!, StringComparison.Ordinal);
        Assert.Contains("ep-denied", result.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScanFailure_IsReportedAndDoesNotPretendTheEndpointsAreMuted()
    {
        source.FailScan = true;

        using var handler = NewHandler();
        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Null(result.VerifiedState);
        Assert.Empty(result.Items);
        Assert.Contains("could not enumerate capture endpoints", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("audio service unavailable", result.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoActiveEndpoints_IsAHonestNoOpAndTheGuardArmsForALaterMicrophone()
    {
        using var handler = NewHandler(guardInterval: TimeSpan.Zero);
        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("no active capture endpoints", result.VerifiedState);
        Assert.Contains("no active capture endpoints", result.Message!, StringComparison.Ordinal);

        var later = new FakeCaptureEndpoint("ep-later");
        source.Endpoints.Add(later);
        handler.RunGuardNow();

        Assert.True(later.IsMuted);
    }

    [Fact]
    public async Task AnActionOutsideTheMicFamily_FailsWithoutTouchingAnyEndpoint()
    {
        source.Endpoints.Add(new FakeCaptureEndpoint("ep-a"));

        using var handler = NewHandler();
        var result = await handler.ExecuteAsync(MicContexts.For("camera.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(0, source.ScanCalls);
        Assert.Contains("endpoint-mute", result.Message!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TrayNotification_ShowsTheActionAndTheMechanism()
    {
        source.Endpoints.Add(new FakeCaptureEndpoint("ep-a"));

        using var handler = NewHandler();
        var handlerResult = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        var message = ActionNotificationPresenter.BuildMessage(new ActionCompleted
        {
            Timestamp = DateTimeOffset.UtcNow,
            ActionId = "mic.off",
            DeviceKey = "mic",
            Trigger = "test",
            Layer = ActionLayer.L1OperatingSystem,
            Duration = TimeSpan.FromMilliseconds(4),
            Result = new ActionResult
            {
                ActionId = "mic.off",
                DeviceKey = "mic",
                Layer = ActionLayer.L1OperatingSystem,
                Status = handlerResult.Status,
                Mechanism = MicActionHandler.MechanismName,
                Duration = TimeSpan.FromMilliseconds(4),
                VerifiedState = handlerResult.VerifiedState,
                Message = handlerResult.Message,
                Detail = handlerResult.Detail,
                Items = handlerResult.Items,
            },
        });

        Assert.Contains("MIC off (endpoint-mute)", message, StringComparison.Ordinal);
        Assert.Contains("muted 1/1 endpoint(s)", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Off_WhenFailedEndpointDisappearsBeforeRescan_ExcludesItAndReturnsOk()
    {
        var btHeadset = new FakeCaptureEndpoint("ep-bt") { IgnoreSet = true };
        var arrayMic = new FakeCaptureEndpoint("ep-array");
        var rescanArrayMic = new FakeCaptureEndpoint("ep-array", muted: true);
        var scriptedSource = new ScriptedCaptureEndpointSource();
        scriptedSource.Enqueue(btHeadset, arrayMic);
        scriptedSource.Enqueue(rescanArrayMic);

        using var handler = new MicActionHandler(scriptedSource, diagnostics.Write, TimeSpan.Zero, NoWait);
        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("muted 1/1 endpoint(s)", result.VerifiedState);
        Assert.Equal("MIC off (endpoint-mute)", result.Message);
        Assert.Null(result.Detail);
        var item = Assert.Single(result.Items);
        Assert.Equal("ep-array", item.ItemId);
        Assert.Equal(ActionStatus.Ok, item.Status);
        Assert.Equal(2, scriptedSource.ScanCalls);
        Assert.Equal(1, btHeadset.DisposeCount);
        Assert.Equal(1, arrayMic.DisposeCount);
        Assert.Equal(1, rescanArrayMic.DisposeCount);
        Assert.True(diagnostics.Contains("mic: endpoint ep-bt became inactive while muting; excluding from readback."));
    }

    [Fact]
    public async Task Off_WhenFailedEndpointIsStillPresentOnRescan_RemainsPartial()
    {
        var stubborn = new FakeCaptureEndpoint("ep-stubborn") { IgnoreSet = true };
        var working = new FakeCaptureEndpoint("ep-working");
        var rescanStubborn = new FakeCaptureEndpoint("ep-stubborn");
        var rescanWorking = new FakeCaptureEndpoint("ep-working", muted: true);
        var scriptedSource = new ScriptedCaptureEndpointSource();
        scriptedSource.Enqueue(stubborn, working);
        scriptedSource.Enqueue(rescanStubborn, rescanWorking);

        using var handler = new MicActionHandler(scriptedSource, diagnostics.Write, TimeSpan.Zero, NoWait);
        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.Equal("muted 1/2 endpoint(s)", result.VerifiedState);
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(2, scriptedSource.ScanCalls);
        Assert.Equal(1, rescanStubborn.DisposeCount);
        Assert.Equal(1, rescanWorking.DisposeCount);
    }

    [Fact]
    public async Task Off_WhenSoleEndpointDisappearsBeforeRescan_ReturnsOkNoActiveEndpoints()
    {
        var btHeadset = new FakeCaptureEndpoint("ep-bt") { IgnoreSet = true };
        var scriptedSource = new ScriptedCaptureEndpointSource();
        scriptedSource.Enqueue(btHeadset);
        scriptedSource.Enqueue();

        using var handler = new MicActionHandler(scriptedSource, diagnostics.Write, TimeSpan.Zero, NoWait);
        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("no active capture endpoints", result.VerifiedState);
        Assert.Equal("MIC off (endpoint-mute): no active capture endpoints.", result.Message);
        Assert.Empty(result.Items);
        Assert.Equal(2, scriptedSource.ScanCalls);
        Assert.Equal(1, btHeadset.DisposeCount);
        Assert.True(diagnostics.Contains("mic: endpoint ep-bt became inactive while muting; excluding from readback."));
    }

    [Fact]
    public async Task On_WhenEndpointFailsReadback_DoesNotRescanOrIgnoreFailure()
    {
        var stubborn = new FakeCaptureEndpoint("ep-stubborn", muted: true) { IgnoreSet = true };
        var scriptedSource = new ScriptedCaptureEndpointSource();
        scriptedSource.Enqueue(stubborn);
        scriptedSource.Enqueue();

        using var handler = new MicActionHandler(scriptedSource, diagnostics.Write, TimeSpan.Zero, NoWait);
        var result = await handler.ExecuteAsync(MicContexts.For("mic.on"), CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(1, scriptedSource.ScanCalls);
    }

    [Fact]
    public async Task Off_WhenRescanThrows_PreservesOriginalFailure()
    {
        var btHeadset = new FakeCaptureEndpoint("ep-bt") { IgnoreSet = true };
        var working = new FakeCaptureEndpoint("ep-working");
        var scriptedSource = new ScriptedCaptureEndpointSource();
        scriptedSource.Enqueue(btHeadset, working);
        scriptedSource.EnqueueError(new InvalidOperationException("audio service unavailable"));

        using var handler = new MicActionHandler(scriptedSource, diagnostics.Write, TimeSpan.Zero, NoWait);
        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);

        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.Equal("muted 1/2 endpoint(s)", result.VerifiedState);
        Assert.Equal(2, scriptedSource.ScanCalls);
        Assert.True(diagnostics.Contains("mic: endpoint re-scan failed"));
    }

    [Fact]
    public async Task DisarmGuard_StopsTimerAndPreventsReMutingRestoredEndpoints()
    {
        var existing = new FakeCaptureEndpoint("ep-a");
        source.Endpoints.Add(existing);

        using var handler = NewHandler(guardInterval: TimeSpan.FromMilliseconds(25));
        var result = await handler.ExecuteAsync(MicContexts.For("mic.off"), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.True(existing.IsMuted);

        handler.DisarmGuard();

        existing.ForceState(false);
        var later = new FakeCaptureEndpoint("ep-later");
        source.Endpoints.Add(later);

        await Task.Delay(80);
        handler.RunGuardNow();

        Assert.False(existing.IsMuted);
        Assert.False(later.IsMuted);
    }

    [Fact]
    public async Task Toggle_AfterPartialMuteWithStubbornEndpoint_UnmutesInsteadOfLoopingOnMute()
    {
        var normal = new FakeCaptureEndpoint("ep-normal");
        var stubborn = new FakeCaptureEndpoint("ep-bt") { IgnoreSet = true };
        source.Endpoints.AddRange(new[] { normal, stubborn });

        using var handler = NewHandler(guardInterval: TimeSpan.Zero);

        var firstResult = await handler.ExecuteAsync(MicContexts.For("mic.toggle"), CancellationToken.None);
        Assert.Equal(ActionStatus.Partial, firstResult.Status);
        Assert.True(normal.IsMuted);
        Assert.False(stubborn.IsMuted);
        Assert.Contains("MIC off (endpoint-mute)", firstResult.Message!, StringComparison.Ordinal);

        var secondResult = await handler.ExecuteAsync(MicContexts.For("mic.toggle"), CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, secondResult.Status);
        Assert.False(normal.IsMuted);
        Assert.False(stubborn.IsMuted);
        Assert.Contains("MIC on (endpoint-mute)", secondResult.Message!, StringComparison.Ordinal);

        var later = new FakeCaptureEndpoint("ep-later");
        source.Endpoints.Add(later);
        handler.RunGuardNow();
        Assert.False(later.IsMuted);
    }

    private sealed class ScriptedCaptureEndpointSource : ICaptureEndpointSource
    {
        private readonly Queue<Func<IReadOnlyList<ICaptureEndpoint>>> scans = new();

        public int ScanCalls { get; private set; }

        public void Enqueue(params ICaptureEndpoint[] endpoints) =>
            scans.Enqueue(() => endpoints);

        public void EnqueueError(Exception exception) =>
            scans.Enqueue(() => throw exception);

        public IReadOnlyList<ICaptureEndpoint> GetActiveCaptureEndpoints()
        {
            ScanCalls++;
            if (scans.Count == 0)
            {
                return Array.Empty<ICaptureEndpoint>();
            }

            return scans.Dequeue()();
        }
    }

    private static readonly CaptureEndpointMute NoWait = new(
        verifyTimeout: TimeSpan.Zero,
        pollInterval: TimeSpan.FromMilliseconds(1),
        reissueAfter: TimeSpan.Zero,
        wait: _ => { });

    private MicActionHandler NewHandler(TimeSpan? guardInterval = null) =>
        new(source, diagnostics.Write, guardInterval ?? TimeSpan.Zero, NoWait);

    [Fact]
    public async Task Off_WithTargetDevice_MutesOnlyTargetedEndpoint_AndGuardRespectsTarget()
    {
        var targeted = new FakeCaptureEndpoint("ep-a");
        var other = new FakeCaptureEndpoint("ep-b");
        source.Endpoints.AddRange(new[] { targeted, other });

        using var handler = new MicActionHandler(source, diagnostics.Write, TimeSpan.FromMilliseconds(5000), NoWait);
        var context = new ActionContext
        {
            ActionId = "mic.off",
            DeviceKey = "mic",
            Layer = ActionLayer.UserSession,
            Trigger = "hotkey",
            TargetDevice = "ep-a",
        };

        var result = await handler.ExecuteAsync(context, CancellationToken.None);
        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.True(targeted.IsMuted);
        Assert.False(other.IsMuted);

        // Guard re-scan must leave untargeted endpoint alone.
        handler.RunGuardNow();
        Assert.False(other.IsMuted);

        // Missing target fails cleanly without mutating either mic.
        var missing = await handler.ExecuteAsync(
            context with { TargetDevice = "ep-nonexistent" },
            CancellationToken.None);
        Assert.Equal(ActionStatus.Failed, missing.Status);
        Assert.False(other.IsMuted);
    }
}
