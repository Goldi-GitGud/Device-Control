using Windows.Media.Core;
using Windows.Media.Playback;

namespace DeviceControl.App.Windows.Actions.Audio;

public sealed class HybridAudioPlayer : IAudioPlayer, IDisposable
{
    private readonly WinmmAudioPlayer winmmPlayer = new();
    private MediaPlayer? mediaPlayer;
    private MediaSource? activeMediaSource;
    private int disposed;

    public int LastError { get; private set; }

    public string? LastErrorDetail { get; private set; }

    public void Stop()
    {
        winmmPlayer.Stop();
        StopMediaPlayerOnly();
    }

    public bool TryPlay(string filePath)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        LastError = 0;
        LastErrorDetail = null;

        if (!File.Exists(filePath))
        {
            LastError = 2;
            LastErrorDetail = "Audio file not found.";
            return false;
        }

        if (string.Equals(Path.GetExtension(filePath), ".wav", StringComparison.OrdinalIgnoreCase))
        {
            StopMediaPlayerOnly();
            var accepted = winmmPlayer.TryPlay(filePath);
            LastError = winmmPlayer.LastError;
            return accepted;
        }

        winmmPlayer.Stop();
        StopMediaPlayerOnly();

        try
        {
            var fullPath = Path.GetFullPath(filePath);
            var info = new FileInfo(fullPath);
            if (info.Length == 0)
            {
                LastErrorDetail = "Audio file is empty.";
                return false;
            }

            mediaPlayer ??= new MediaPlayer
            {
                AutoPlay = false,
            };

            var source = MediaSource.CreateFromUri(new Uri(fullPath));
            activeMediaSource = source;
            mediaPlayer.Source = source;
            mediaPlayer.Play();
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LastError = exception.HResult;
            LastErrorDetail = $"{exception.GetType().Name}: {exception.Message}";
            StopMediaPlayerOnly();
            return false;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        winmmPlayer.Stop();
        StopMediaPlayerOnly();

        if (mediaPlayer is not null)
        {
            try
            {
                mediaPlayer.Dispose();
            }
            catch (Exception)
            {
            }

            mediaPlayer = null;
        }
    }

    private void StopMediaPlayerOnly()
    {
        if (mediaPlayer is not null)
        {
            try
            {
                mediaPlayer.Pause();
                mediaPlayer.Source = null;
            }
            catch (Exception)
            {
            }
        }

        if (activeMediaSource is not null)
        {
            try
            {
                activeMediaSource.Dispose();
            }
            catch (Exception)
            {
            }

            activeMediaSource = null;
        }
    }
}
