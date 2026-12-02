namespace DeviceControl.Core.Audio;

public interface ICaptureEndpoint : IDisposable
{
    string Id { get; }

    string? DisplayName => null;

    bool IsMuted { get; }

    void SetMuted(bool muted);
}

public interface ICaptureEndpointSource
{
    IReadOnlyList<ICaptureEndpoint> GetActiveCaptureEndpoints();
}
