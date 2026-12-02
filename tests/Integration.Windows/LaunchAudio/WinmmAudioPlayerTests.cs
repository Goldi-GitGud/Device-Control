using System.Text;
using DeviceControl.App.Windows.Actions.Audio;
using Xunit;

namespace DeviceControl.Integration.Windows.LaunchAudio;

public sealed class WinmmAudioPlayerTests
{
    [Fact]
    public void TryPlay_OnMissingFile_ReturnsFalseAndReportsAWin32Error()
    {
        var missing = Path.Combine(
            Path.GetTempPath(),
            "devicecontrol-missing-" + Guid.NewGuid().ToString("N") + ".wav");

        var player = new WinmmAudioPlayer();

        Assert.False(player.TryPlay(missing));
        Assert.NotEqual(0, player.LastError);
        Assert.Equal(2, player.LastError);
    }

    [Fact]
    public void Stop_BeforeAnyPlay_IsANoOp()
    {
        var player = new WinmmAudioPlayer();

        var exception = Record.Exception(player.Stop);

        Assert.Null(exception);
    }

    [Fact]
    public void SilentWav_PlaysRestartsAndStops()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "devicecontrol-silent-" + Guid.NewGuid().ToString("N") + ".wav");
        var player = new WinmmAudioPlayer();

        try
        {
            WriteSilentWav(path, milliseconds: 100);
            Assert.True(File.Exists(path));

            Assert.True(player.TryPlay(path), "the OS must accept the asynchronous play request");
            Assert.Equal(0, player.LastError);

            // Restart: a second play of the same file must also be accepted, replacing the first.
            Assert.True(player.TryPlay(path), "a second play must restart playback");

            player.Stop();
        }
        finally
        {
            player.Stop();
            DeleteWithRetry(path);
        }

        Assert.False(File.Exists(path), "the generated WAV must be deleted");
    }

    private static void WriteSilentWav(string path, int milliseconds)
    {
        const int sampleRate = 44_100;
        const short channels = 1;
        const short bitsPerSample = 16;

        var sampleCount = sampleRate * milliseconds / 1000;
        var blockAlign = (short)(channels * bitsPerSample / 8);
        var byteRate = sampleRate * blockAlign;
        var dataSize = sampleCount * blockAlign;

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new BinaryWriter(stream, Encoding.ASCII);

        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));

        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write(blockAlign);
        writer.Write(bitsPerSample);

        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);
        writer.Write(new byte[dataSize]);
    }

    private static void DeleteWithRetry(string path)
    {
        for (var attempt = 0; attempt < 20 && File.Exists(path); attempt++)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
                // The playback thread may still hold the file briefly after Stop.
                Thread.Sleep(25);
            }
        }
    }

    [Fact]
    public void HybridPlayer_MissingAndEmptyFiles_FailCleanlyAndWavPlaysThroughFastPath()
    {
        using var player = new HybridAudioPlayer();

        var missing = Path.Combine(
            Path.GetTempPath(),
            "devicecontrol-missing-" + Guid.NewGuid().ToString("N") + ".mp3");
        Assert.False(player.TryPlay(missing));
        Assert.Equal(2, player.LastError);
        Assert.Contains("not found", player.LastErrorDetail, StringComparison.OrdinalIgnoreCase);

        var emptyMp3 = Path.Combine(
            Path.GetTempPath(),
            "devicecontrol-empty-" + Guid.NewGuid().ToString("N") + ".mp3");
        var wavPath = Path.Combine(
            Path.GetTempPath(),
            "devicecontrol-hybrid-" + Guid.NewGuid().ToString("N") + ".wav");

        try
        {
            File.WriteAllBytes(emptyMp3, Array.Empty<byte>());
            Assert.False(player.TryPlay(emptyMp3));
            Assert.Contains("empty", player.LastErrorDetail, StringComparison.OrdinalIgnoreCase);

            WriteSilentWav(wavPath, milliseconds: 80);
            Assert.True(player.TryPlay(wavPath));
            Assert.Equal(0, player.LastError);
            player.Stop();
            player.Dispose();
            player.Dispose();
        }
        finally
        {
            DeleteWithRetry(emptyMp3);
            DeleteWithRetry(wavPath);
        }
    }
}
