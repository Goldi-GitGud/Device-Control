using System.Runtime.InteropServices;
using System.Text;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;

namespace DeviceControl.App.Windows.Tray;

public enum ActionFeedbackTone
{
    Off,
    On,
    Error,
}

public interface IActionSoundPlayer
{
    void Play(ActionFeedbackTone tone);
}

public sealed class NullActionSoundPlayer : IActionSoundPlayer
{
    public static NullActionSoundPlayer Instance { get; } = new();

    private NullActionSoundPlayer()
    {
    }

    public void Play(ActionFeedbackTone tone)
    {
    }
}

public sealed class WinmmActionSoundPlayer : IActionSoundPlayer
{
    private const uint SoundAsync = 0x0001;
    private const uint SoundNoDefault = 0x0002;
    private const uint SoundMemory = 0x0004;

    private static readonly GCHandle OffHandle = PinWav(ActionFeedbackSound.BuildToneWav(ActionFeedbackTone.Off));
    private static readonly GCHandle OnHandle = PinWav(ActionFeedbackSound.BuildToneWav(ActionFeedbackTone.On));
    private static readonly GCHandle ErrorHandle = PinWav(ActionFeedbackSound.BuildToneWav(ActionFeedbackTone.Error));

    public static WinmmActionSoundPlayer Instance { get; } = new();

    private WinmmActionSoundPlayer()
    {
    }

    public void Play(ActionFeedbackTone tone)
    {
        var pointer = tone switch
        {
            ActionFeedbackTone.Off => OffHandle.AddrOfPinnedObject(),
            ActionFeedbackTone.On => OnHandle.AddrOfPinnedObject(),
            ActionFeedbackTone.Error => ErrorHandle.AddrOfPinnedObject(),
            _ => IntPtr.Zero,
        };

        if (pointer == IntPtr.Zero)
        {
            return;
        }

        try
        {
            _ = NativeMethods.PlaySound(pointer, IntPtr.Zero, SoundMemory | SoundAsync | SoundNoDefault);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // Audio hardware or winmm.dll missing: confirmation tones are strictly best-effort.
        }
    }

    private static GCHandle PinWav(byte[] wavBytes) =>
        GCHandle.Alloc(wavBytes, GCHandleType.Pinned);

    internal static class NativeMethods
    {
        [DllImport("winmm.dll", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);
    }
}

public sealed class ActionSoundFeedbackObserver : IActionObserver
{
    private readonly IActionSoundPlayer player;
    private readonly Func<bool> isEnabled;

    public ActionSoundFeedbackObserver(IActionSoundPlayer player, Func<bool>? isEnabled = null)
    {
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.isEnabled = isEnabled ?? (static () => true);
    }

    public void OnCompleted(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        try
        {
            if (!isEnabled())
            {
                return;
            }

            if (ActionFeedbackSound.Classify(completed) is { } tone)
            {
                player.Play(tone);
            }
        }
        catch (Exception)
        {
            // Observers must never break dispatch.
        }
    }
}

public static class ActionFeedbackSound
{
    private const int SampleRate = 44100;
    private const double Amplitude = 0.16;

    public static ActionFeedbackTone? Classify(ActionCompleted completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        if (!ActionNotificationPresenter.ShouldNotify(completed))
        {
            return null;
        }

        var actionId = completed.ActionId;
        var result = completed.Result;

        if (actionId.StartsWith("audio.", StringComparison.OrdinalIgnoreCase)
            && result.Status == ActionStatus.Ok)
        {
            return null;
        }

        if (result.Status != ActionStatus.Ok
            || string.Equals(result.Mechanism, "not-implemented", StringComparison.Ordinal))
        {
            return ActionFeedbackTone.Error;
        }

        if (ConfigActionCatalog.IsScreenAction(actionId))
        {
            if (!string.IsNullOrWhiteSpace(result.Detail))
            {
                return ActionFeedbackTone.Error;
            }

            return IsActiveFromStateOrAction(result.VerifiedState, actionId, offMeansActive: false)
                ? ActionFeedbackTone.Off
                : ActionFeedbackTone.On;
        }

        if (string.Equals(actionId, ConfigActionCatalog.PanicAll, StringComparison.Ordinal)
            || actionId.StartsWith(ConfigActionCatalog.ProfileActionPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return ActionFeedbackTone.Off;
        }

        if (string.Equals(actionId, ConfigActionCatalog.PanicRestore, StringComparison.Ordinal))
        {
            return ActionFeedbackTone.On;
        }

        if (actionId.StartsWith("obs.privacy.", StringComparison.OrdinalIgnoreCase))
        {
            var active = !string.IsNullOrWhiteSpace(result.VerifiedState)
                ? result.VerifiedState.Contains("privacy", StringComparison.OrdinalIgnoreCase)
                : actionId.EndsWith(".off", StringComparison.OrdinalIgnoreCase);
            return active ? ActionFeedbackTone.Off : ActionFeedbackTone.On;
        }

        if (actionId.StartsWith("mic.", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(result.VerifiedState))
            {
                var trimmed = result.VerifiedState.Trim();
                if (trimmed.StartsWith("unmuted", StringComparison.OrdinalIgnoreCase))
                {
                    return ActionFeedbackTone.On;
                }

                if (trimmed.StartsWith("muted", StringComparison.OrdinalIgnoreCase))
                {
                    return ActionFeedbackTone.Off;
                }
            }

            return actionId.EndsWith(".off", StringComparison.OrdinalIgnoreCase)
                ? ActionFeedbackTone.Off
                : ActionFeedbackTone.On;
        }

        if (actionId.StartsWith("camera.", StringComparison.OrdinalIgnoreCase)
            || actionId.StartsWith("vcam.", StringComparison.OrdinalIgnoreCase)
            || actionId.StartsWith("bluetooth.", StringComparison.OrdinalIgnoreCase)
            || actionId.StartsWith("wifi.", StringComparison.OrdinalIgnoreCase)
            || actionId.StartsWith("ethernet.", StringComparison.OrdinalIgnoreCase))
        {
            return IsDeviceCut(result.VerifiedState, actionId)
                ? ActionFeedbackTone.Off
                : ActionFeedbackTone.On;
        }

        return ActionFeedbackTone.On;
    }

    internal static byte[] BuildToneWav(ActionFeedbackTone tone)
    {
        (double Hz1, int Ms1, int GapMs, double Hz2, int Ms2) spec = tone switch
        {
            ActionFeedbackTone.Off => (659.25, 60, 15, 493.88, 90),
            ActionFeedbackTone.On => (523.25, 60, 15, 698.46, 90),
            ActionFeedbackTone.Error => (329.63, 75, 30, 293.66, 105),
            _ => throw new ArgumentOutOfRangeException(nameof(tone), tone, null),
        };

        var samples1 = (int)(SampleRate * (spec.Ms1 / 1000.0));
        var gapSamples = (int)(SampleRate * (spec.GapMs / 1000.0));
        var samples2 = (int)(SampleRate * (spec.Ms2 / 1000.0));
        var totalSamples = samples1 + gapSamples + samples2;
        var dataBytes = totalSamples * 2;

        var wav = new byte[44 + dataBytes];
        WriteAscii(wav, 0, "RIFF");
        WriteInt32(wav, 4, 36 + dataBytes);
        WriteAscii(wav, 8, "WAVE");
        WriteAscii(wav, 12, "fmt ");
        WriteInt32(wav, 16, 16);
        WriteInt16(wav, 20, 1);
        WriteInt16(wav, 22, 1);
        WriteInt32(wav, 24, SampleRate);
        WriteInt32(wav, 28, SampleRate * 2);
        WriteInt16(wav, 32, 2);
        WriteInt16(wav, 34, 16);
        WriteAscii(wav, 36, "data");
        WriteInt32(wav, 40, dataBytes);

        WriteSineNote(wav, headerBytes: 44, sampleOffset: 0, sampleCount: samples1, spec.Hz1);
        WriteSineNote(wav, headerBytes: 44, sampleOffset: samples1 + gapSamples, sampleCount: samples2, spec.Hz2);
        return wav;
    }

    private static void WriteSineNote(byte[] wav, int headerBytes, int sampleOffset, int sampleCount, double hz)
    {
        var fadeSamples = Math.Max(1, Math.Min(sampleCount / 4, (int)(SampleRate * 0.012)));
        for (var i = 0; i < sampleCount; i++)
        {
            var envelope = 1.0;
            if (i < fadeSamples)
            {
                envelope = 0.5 * (1.0 - Math.Cos(Math.PI * i / fadeSamples));
            }
            else if (i >= sampleCount - fadeSamples)
            {
                var remaining = sampleCount - 1 - i;
                envelope = 0.5 * (1.0 - Math.Cos(Math.PI * remaining / fadeSamples));
            }

            var sample = Math.Sin(2.0 * Math.PI * hz * i / SampleRate) * Amplitude * envelope;
            var pcm = (short)Math.Clamp(Math.Round(sample * short.MaxValue), short.MinValue, short.MaxValue);
            WriteInt16(wav, headerBytes + ((sampleOffset + i) * 2), pcm);
        }
    }

    private static bool IsActiveFromStateOrAction(string? verifiedState, string actionId, bool offMeansActive)
    {
        if (!string.IsNullOrWhiteSpace(verifiedState))
        {
            var trimmed = verifiedState.Trim();
            if (trimmed.Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                return !offMeansActive;
            }

            if (trimmed.Equals("on", StringComparison.OrdinalIgnoreCase))
            {
                return offMeansActive;
            }
        }

        return actionId.EndsWith(".off", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDeviceCut(string? verifiedState, string actionId)
    {
        if (!string.IsNullOrWhiteSpace(verifiedState))
        {
            var trimmed = verifiedState.Trim();
            if (trimmed.Contains("disabled", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("off", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (trimmed.Contains("enabled", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("on", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return actionId.EndsWith(".off", StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteAscii(byte[] buffer, int offset, string text) =>
        Encoding.ASCII.GetBytes(text, 0, text.Length, buffer, offset);

    private static void WriteInt32(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    private static void WriteInt16(byte[] buffer, int offset, short value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
    }
}
