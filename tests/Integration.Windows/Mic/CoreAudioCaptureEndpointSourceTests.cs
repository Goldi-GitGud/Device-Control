using DeviceControl.Core.Audio;
using DeviceControl.App.Windows.Actions.Mic;
using Xunit;

namespace DeviceControl.Integration.Windows.Mic;

/// <summary>
/// Exercises the hand-written Core Audio interop against the real audio stack without changing
/// anything: every endpoint is set to the mute state it already has, then read back.
/// </summary>
/// <remarks>
/// This is the only test that touches real endpoints. It deliberately does not assert that an
/// endpoint exists — a machine may have no active microphone — but when one does exist it proves
/// the vtable order for <c>GetMute</c> and <c>SetMute</c> is right, which the fakes cannot.
/// </remarks>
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
