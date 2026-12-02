namespace DeviceControl.App.Windows.Actions.Audio;

public interface IAudioPlayer
{
    int LastError => 0;

    string? LastErrorDetail => null;

    void Stop();

    bool TryPlay(string filePath);
}
