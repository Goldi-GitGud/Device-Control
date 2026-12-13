using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Actions.Audio;

public sealed partial class WinmmAudioPlayer : IAudioPlayer
{
    private const uint SoundAsync = 0x0001;
    private const uint SoundNoDefault = 0x0002;
    private const uint SoundFileName = 0x00020000;

    private const int ErrorFileNotFound = 2;

    public int LastError { get; private set; }

    public void Stop()
    {
        try
        {
            // Flags 0 with a null sound stops whatever this process is playing.
            _ = PlaySound(null, IntPtr.Zero, 0);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // Stopping is best effort; TryPlay reports the missing API.
        }
    }

    public bool TryPlay(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        LastError = 0;

        // PlaySound with SND_ASYNC queues the file and returns true even when it does not
        // exist; the failure happens later on the playback thread, where no caller can see it.
        // Report the missing file here so a failure is observable at the call site.
        if (!File.Exists(filePath))
        {
            LastError = ErrorFileNotFound;
            return false;
        }

        try
        {
            if (PlaySound(filePath, IntPtr.Zero, SoundFileName | SoundAsync | SoundNoDefault))
            {
                return true;
            }

            LastError = Marshal.GetLastPInvokeError();
            return false;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // The in-box winmm.dll is missing: no Win32 last-error is available for that.
            LastError = 0;
            return false;
        }
    }

    [LibraryImport("winmm.dll", EntryPoint = "PlaySoundW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PlaySound(string? sound, IntPtr module, uint flags);
}
