using System.Runtime.InteropServices;
using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Actions.Audio;

/// <summary>
/// Plays one configured WAV file, stopping the previous sound first.
/// </summary>
/// <remarks>
/// <para>
/// <b>Overlap policy:</b> the owner default is "restart the previous sound" (stop old, play new).
/// Two requests never mix. All handlers that share one player must also share one gate object;
/// <see cref="AudioActionHandlerProvider"/> does that, so stop/play pairs cannot interleave even
/// between two different audio actions.
/// </para>
/// <para>
/// <b>Readback:</b> asynchronous playback cannot be observed directly. The verified state is
/// <c>playing &lt;path&gt; (async accepted)</c>, which records exactly what was verified: the OS
/// accepted the asynchronous playback request. It does not claim that audio was audible.
/// If the OS call fails, the result is <see cref="ActionStatus.Failed"/>.
/// </para>
/// <para>
/// Only <c>.wav</c> files are supported by this build. Validation failures never throw.
/// </para>
/// </remarks>
public sealed class AudioActionHandler : IActionHandler
{
    /// <summary>The stable mechanism label reported to the dispatcher.</summary>
    public const string MechanismName = "sound";

    private readonly string filePath;
    private readonly IAudioPlayer player;
    private readonly object gate;

    /// <summary>
    /// Creates a handler for one audio file.
    /// </summary>
    /// <param name="filePath">Absolute path to a <c>.wav</c> file.</param>
    /// <param name="player">Playback seam; the default uses <c>winmm</c>.</param>
    /// <param name="playbackGate">
    /// Optional shared lock. Handlers that use the same player must pass the same object so a
    /// stop/play pair cannot interleave with another handler's pair.
    /// </param>
    public AudioActionHandler(string? filePath, IAudioPlayer? player = null, object? playbackGate = null)
    {
        this.filePath = filePath ?? string.Empty;
        this.player = player ?? new WinmmAudioPlayer();
        gate = playbackGate ?? new object();
    }

    /// <inheritdoc />
    public string Mechanism => MechanismName;

    /// <inheritdoc />
    public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"Audio action '{context.ActionId}' has no file configured.",
                "Set $.actions[].file to an absolute .wav path."));
        }

        if (!ActionTargetPath.IsFullyQualifiedFile(filePath))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"Audio file must be a fully qualified absolute path to a file: '{filePath}'.",
                "Set $.actions[].file to a fully qualified path. Relative, drive-relative, device, "
                    + "and directory paths are rejected because the application working directory "
                    + "is not controlled."));
        }

        if (!File.Exists(filePath))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"Audio file not found: '{filePath}'.",
                "The configured path does not exist at invocation time."));
        }

        if (!string.Equals(Path.GetExtension(filePath), ".wav", StringComparison.OrdinalIgnoreCase))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"Only .wav is supported in this build; '{filePath}' is not a .wav file.",
                "Convert the file to WAV or remove the audio action."));
        }

        bool accepted;
        lock (gate)
        {
            // Checking again after the lock keeps a request that waited behind another
            // playback from starting once the dispatcher has already cancelled it.
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                player.Stop();
                accepted = player.TryPlay(filePath);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return ValueTask.FromResult(ActionHandlerResult.Failed(
                    $"The sound could not be played: {exception.Message}",
                    exception.GetType().Name + ": " + exception.Message));
            }
        }

        if (!accepted)
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"The sound could not be played: the OS rejected '{filePath}'.",
                DescribePlayerFailure(player.LastError)));
        }

        return ValueTask.FromResult(ActionHandlerResult.Ok(
            $"playing {filePath} (async accepted)",
            $"Playing {Path.GetFileName(filePath)}."));
    }

    private static string DescribePlayerFailure(int win32Error)
    {
        if (win32Error == 0)
        {
            return "PlaySound returned false; no audio was started.";
        }

        return $"PlaySound failed (Win32 error {win32Error}: "
            + Marshal.GetPInvokeErrorMessage(win32Error) + "); no audio was started.";
    }
}
