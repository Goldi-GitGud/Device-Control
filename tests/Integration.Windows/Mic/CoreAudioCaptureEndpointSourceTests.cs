using DeviceControl.App.Windows.Actions.Mic;
using DeviceControl.Windows.Audio;
using Xunit;

namespace DeviceControl.Integration.Windows.Mic;

public sealed class CoreAudioCaptureEndpointSourceTests
{
    [Fact]
    public void RealSource_EnumeratesAndRoundTripsEachCurrentMuteState()
    {
        var source = new CoreAudioCaptureEndpointSource();
        var endpoints = source.GetActiveCaptureEndpoints();

        try
        {
            foreach (var endpoint in endpoints)
            {
                Assert.False(string.IsNullOrWhiteSpace(endpoint.Id));

                var before = endpoint.IsMuted;
                endpoint.SetMuted(before);
                var after = endpoint.IsMuted;

                Assert.Equal(before, after);
            }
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
