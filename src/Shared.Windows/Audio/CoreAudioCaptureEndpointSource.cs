using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DeviceControl.Core.Audio;

namespace DeviceControl.Windows.Audio;

[SupportedOSPlatform("windows")]
public sealed class CoreAudioCaptureEndpointSource : ICaptureEndpointSource
{
    public IReadOnlyList<ICaptureEndpoint> GetActiveCaptureEndpoints() =>
        GetActiveCaptureEndpoints(includeDisplayNames: false);

    public IReadOnlyList<ICaptureEndpoint> GetActiveCaptureEndpoints(bool includeDisplayNames)
    {
        var enumerator = (CoreAudioInterop.IMMDeviceEnumerator)
            new CoreAudioInterop.MMDeviceEnumeratorComObject();

        try
        {
            CoreAudioInterop.ThrowIfFailed(
                enumerator.EnumAudioEndpoints(
                    CoreAudioInterop.DataFlowCapture,
                    CoreAudioInterop.DeviceStateActive,
                    out var collection),
                "EnumAudioEndpoints(capture, active)");

            try
            {
                CoreAudioInterop.ThrowIfFailed(collection.GetCount(out var count), "IMMDeviceCollection.GetCount");

                var endpoints = new List<ICaptureEndpoint>((int)count);
                for (var index = 0u; index < count; index++)
                {
                    CoreAudioInterop.IMMDevice? device = null;
                    object? activatedInterface = null;
                    try
                    {
                        CoreAudioInterop.ThrowIfFailed(
                            collection.Item(index, out var acquired),
                            "IMMDeviceCollection.Item(" + index + ")");
                        device = acquired;

                        CoreAudioInterop.ThrowIfFailed(acquired.GetId(out var id), "IMMDevice.GetId");

                        var displayName = includeDisplayNames
                            ? CoreAudioInterop.TryReadFriendlyName(acquired)
                            : null;

                        var interfaceId = typeof(CoreAudioInterop.IAudioEndpointVolume).GUID;
                        CoreAudioInterop.ThrowIfFailed(
                            acquired.Activate(
                                ref interfaceId,
                                CoreAudioInterop.ClassContextAll,
                                IntPtr.Zero,
                                out var activated),
                            "IMMDevice.Activate(IAudioEndpointVolume)");

                        activatedInterface = activated;
                        var volume = activated as CoreAudioInterop.IAudioEndpointVolume
                            ?? throw new InvalidOperationException(
                                "The activated endpoint object does not implement IAudioEndpointVolume.");

                        // Ownership of both references moves into the endpoint handle; the finally
                        // block must not release them as well.
                        endpoints.Add(new CoreAudioCaptureEndpoint(id, displayName, acquired, volume));
                        device = null;
                        activatedInterface = null;
                    }
                    finally
                    {
                        CoreAudioInterop.Release(activatedInterface);
                        CoreAudioInterop.Release(device);
                    }
                }

                return endpoints;
            }
            finally
            {
                CoreAudioInterop.Release(collection);
            }
        }
        finally
        {
            CoreAudioInterop.Release(enumerator);
        }
    }

    private sealed class CoreAudioCaptureEndpoint : ICaptureEndpoint
    {
        private CoreAudioInterop.IMMDevice? device;
        private CoreAudioInterop.IAudioEndpointVolume? volume;
        private int disposed;

        internal CoreAudioCaptureEndpoint(
            string id,
            string? displayName,
            CoreAudioInterop.IMMDevice device,
            CoreAudioInterop.IAudioEndpointVolume volume)
        {
            Id = id;
            DisplayName = displayName;
            this.device = device;
            this.volume = volume;
        }

        public string Id { get; }

        public string? DisplayName { get; }

        public bool IsMuted
        {
            get
            {
                var current = volume ?? throw new ObjectDisposedException(nameof(ICaptureEndpoint));
                CoreAudioInterop.ThrowIfFailed(current.GetMute(out var muted), "IAudioEndpointVolume.GetMute");
                return muted;
            }
        }

        public void SetMuted(bool muted)
        {
            var current = volume ?? throw new ObjectDisposedException(nameof(ICaptureEndpoint));
            CoreAudioInterop.ThrowIfFailed(
                current.SetMute(muted, IntPtr.Zero),
                "IAudioEndpointVolume.SetMute");
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            CoreAudioInterop.Release(volume);
            CoreAudioInterop.Release(device);
            volume = null;
            device = null;
        }
    }
}
