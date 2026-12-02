using System.Runtime.InteropServices;
using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Actions.Audio;

public sealed class AudioActionHandler : IActionHandler
{
    public const string MechanismName = "sound";

    private static readonly HashSet<string> SupportedExtensionSet = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav",
        ".mp3",
        ".m4a",
        ".aac",
        ".wma",
        ".flac",
    };

    private readonly string filePath;
    private readonly IAudioPlayer player;
    private readonly object gate;

    public AudioActionHandler(string? filePath, IAudioPlayer? player = null, object? playbackGate = null)
    {
        this.filePath = filePath ?? string.Empty;
        this.player = player ?? new HybridAudioPlayer();
        gate = playbackGate ?? new object();
    }

    public static IReadOnlyCollection<string> SupportedExtensions => SupportedExtensionSet;

    public static bool IsSupportedExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return SupportedExtensionSet.Contains(Path.GetExtension(path.Trim()));
    }

    public string Mechanism => MechanismName;

    public ValueTask<ActionHandlerResult> ExecuteAsync(ActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"Audio action '{context.ActionId}' has no file configured.",
                "Set $.actions[].file to an absolute audio file path (.wav, .mp3, .m4a, .aac, .wma, or .flac)."));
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

        if (!IsSupportedExtension(filePath))
        {
            return ValueTask.FromResult(ActionHandlerResult.Failed(
                $"Unsupported audio format: '{filePath}'. Supported formats are .wav, .mp3, .m4a, .aac, .wma, and .flac.",
                "Convert the file to a supported audio format or update the audio action."));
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
                DescribePlayerFailure(player)));
        }

        return ValueTask.FromResult(ActionHandlerResult.Ok(
            $"playing {filePath} (async accepted)",
            $"Playing {Path.GetFileName(filePath)}."));
    }

    private static string DescribePlayerFailure(IAudioPlayer player)
    {
        if (!string.IsNullOrWhiteSpace(player.LastErrorDetail))
        {
            return player.LastErrorDetail;
        }

        if (player.LastError == 0)
        {
            return "The audio player rejected playback; no audio was started.";
        }

        return $"PlaySound failed (Win32 error {player.LastError}: "
            + Marshal.GetPInvokeErrorMessage(player.LastError) + "); no audio was started.";
    }
}
