namespace DeviceControl.App.Windows.Actions.Audio;

/// <summary>
/// Plays and stops one sound through the operating system.
/// </summary>
/// <remarks>
/// This is the test seam for <see cref="AudioActionHandler"/>. <see cref="Stop"/> and
/// <see cref="TryPlay"/> are separate calls on purpose: the handler always stops the previous
/// sound before starting the next one, and tests can assert that ordering.
/// </remarks>
public interface IAudioPlayer
{
    /// <summary>
    /// The Win32 error code from the last failed <see cref="TryPlay"/>, or 0 when the last
    /// attempt did not report one. Mirrors how <c>IProcessLauncher</c> surfaces
    /// <c>NativeErrorCode</c>, so callers can quote the OS reason instead of a bare boolean.
    /// </summary>
    /// <remarks>
    /// A default implementation keeps existing players source-compatible; players that can
    /// observe an OS error override it and report a non-zero code.
    /// </remarks>
    int LastError => 0;

    /// <summary>Stops the currently playing sound, if any.</summary>
    void Stop();

    /// <summary>
    /// Starts asynchronous playback of <paramref name="filePath"/>.
    /// </summary>
    /// <returns>True when the OS accepted the request; false when it did not.</returns>
    bool TryPlay(string filePath);
}
