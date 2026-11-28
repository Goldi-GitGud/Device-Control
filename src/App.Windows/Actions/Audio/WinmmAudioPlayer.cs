using System.Runtime.InteropServices;

namespace DeviceControl.App.Windows.Actions.Audio;

/// <summary>
/// Plays WAV files through the in-box <c>winmm.dll</c> <c>PlaySound</c> API.
/// </summary>
/// <remarks>
/// <para>
/// <c>System.Media.SoundPlayer</c> is not part of the referenced framework, and the build takes no
/// audio package, so this is the in-box Win32 path. Playback is asynchronous
/// (<c>SND_ASYNC</c>): the call returns as soon as the sound is queued, and the process keeps a
/// single sound at a time.
/// </para>
/// <para>
/// <see cref="Stop"/> calls <c>PlaySound(null, 0, 0)</c> and <see cref="TryPlay"/> starts the new
/// file, which is how the restart (never mix) overlap policy is implemented.
/// </para>
/// </remarks>
public sealed class WinmmAudioPlayer : IAudioPlayer
{
    private const uint SoundAsync = 0x0001;
    private const uint SoundNoDefault = 0x0002;
    private const uint SoundFileName = 0x00020000;

    /// <summary>The Win32 <c>ERROR_FILE_NOT_FOUND</c> code.</summary>
    private const int ErrorFileNotFound = 2;

    /// <inheritdoc />
    public int LastError { get; private set; }

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(string? sound, IntPtr module, uint flags);
}
