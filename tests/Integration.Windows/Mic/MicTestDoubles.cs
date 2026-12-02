using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Audio;

namespace DeviceControl.Integration.Windows.Mic;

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

    public bool FailRead { get; set; }

    public bool FailSet { get; set; }

    public bool IgnoreSet { get; set; }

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

    public void ForceState(bool value)
    {
        muted = value;
        hasPending = false;
        staleReadsLeft = 0;
    }
}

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

internal sealed class FakeCaptureStream
{
    private readonly FakeCaptureEndpoint endpoint;

    public FakeCaptureStream(FakeCaptureEndpoint endpoint) => this.endpoint = endpoint;

    public bool IsSilenced => endpoint.IsMuted;
}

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
