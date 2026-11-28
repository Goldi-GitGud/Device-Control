using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Audio;

namespace DeviceControl.Integration.Windows.Mic;

/// <summary>
/// One capture endpoint whose mute state and failure modes the test controls.
/// </summary>
/// <remarks>
/// <see cref="Dispose"/> does not invalidate the fake: the real source returns fresh handles on
/// every scan, so a test can hold a reference to observe state after the handler released it.
/// </remarks>
internal sealed class FakeCaptureEndpoint : ICaptureEndpoint
{
    private bool muted;
    private bool pending;
    private bool hasPending;
    private int staleReadsLeft;

    public FakeCaptureEndpoint(string id, bool muted = false)
    {
        Id = id;
        this.muted = muted;
    }

    public string Id { get; }

    public bool IsMuted
    {
        get
        {
            ReadCalls++;
            if (FailRead)
            {
                throw new InvalidOperationException("GetMute failed");
            }

            // A lagging endpoint keeps reporting the old value for a while after an accepted
            // write; the requested value is visible once those stale reads are used up.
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

    /// <summary>Throws from <see cref="IsMuted"/>.</summary>
    public bool FailRead { get; set; }

    /// <summary>Throws from <see cref="SetMuted"/>.</summary>
    public bool FailSet { get; set; }

    /// <summary>Accepts <see cref="SetMuted"/> but leaves the state unchanged, to model a bad readback.</summary>
    public bool IgnoreSet { get; set; }

    /// <summary>
    /// Readbacks that still report the old value after an accepted write. Models the Bluetooth
    /// hands-free endpoint that made M2-6 report a partial failure for a mute that had worked.
    /// </summary>
    public int StaleReadsAfterSet { get; set; }

    public int ReadCalls { get; private set; }

    public int SetCalls { get; private set; }

    public int DisposeCount { get; private set; }

    public void SetMuted(bool value)
    {
        SetCalls++;
        if (FailSet)
        {
            throw new InvalidOperationException("SetMute access denied");
        }

        if (IgnoreSet)
        {
            return;
        }

        pending = value;
        hasPending = true;
        staleReadsLeft = StaleReadsAfterSet;
    }

    public void Dispose() => DisposeCount++;

    /// <summary>Changes the state without recording a set call (a control-panel change).</summary>
    public void ForceState(bool value)
    {
        muted = value;
        hasPending = false;
        staleReadsLeft = 0;
    }
}

/// <summary>Hands back the configured endpoints on every scan.</summary>
internal sealed class FakeCaptureEndpointSource : ICaptureEndpointSource
{
    public List<FakeCaptureEndpoint> Endpoints { get; } = new();

    public bool FailScan { get; set; }

    public int ScanCalls { get; private set; }

    public IReadOnlyList<ICaptureEndpoint> GetActiveCaptureEndpoints()
    {
        ScanCalls++;
        if (FailScan)
        {
            throw new InvalidOperationException("audio service unavailable");
        }

        return Endpoints.Cast<ICaptureEndpoint>().ToList();
    }
}

/// <summary>
/// A capture stream over one endpoint. It is silent exactly when the endpoint is muted, which is
/// the property the M0 functional check measured for existing and new streams.
/// </summary>
internal sealed class FakeCaptureStream
{
    private readonly FakeCaptureEndpoint endpoint;

    public FakeCaptureStream(FakeCaptureEndpoint endpoint) => this.endpoint = endpoint;

    public bool IsSilenced => endpoint.IsMuted;
}

/// <summary>Collects diagnostics so a test can prove a guard failure was not silent.</summary>
internal sealed class RecordingDiagnostics
{
    private readonly object gate = new();
    private readonly List<string> messages = new();

    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (gate)
            {
                return messages.ToArray();
            }
        }
    }

    public void Write(string message)
    {
        lock (gate)
        {
            messages.Add(message);
        }
    }

    public bool Contains(string text) =>
        Messages.Any(message => message.Contains(text, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Builds the action context a dispatcher would supply.</summary>
internal static class MicContexts
{
    public static ActionContext For(string actionId) => new()
    {
        ActionId = actionId,
        DeviceKey = "mic",
        Layer = ActionLayer.L1OperatingSystem,
        Trigger = "test",
    };
}
