using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using DeviceControl.App.Windows.Startup;
using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Actions;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class ActionFeedbackSoundTests
{
    private static ActionCompleted Completed(
        string actionId,
        ActionStatus status,
        string mechanism,
        string? verifiedState = null,
        string? detail = null,
        ActionFailureKind? failure = null,
        string trigger = "hotkey") =>
        new()
        {
            Timestamp = DateTimeOffset.UtcNow,
            ActionId = actionId,
            DeviceKey = "test",
            Trigger = trigger,
            Layer = ActionLayer.UserSession,
            Duration = TimeSpan.FromMilliseconds(10),
            Result = new ActionResult
            {
                ActionId = actionId,
                DeviceKey = "test",
                Layer = ActionLayer.UserSession,
                Status = status,
                Mechanism = mechanism,
                Duration = TimeSpan.FromMilliseconds(10),
                VerifiedState = verifiedState,
                Detail = detail,
                Failure = failure,
            },
        };

    [Fact]
    public void WinmmNativeBinding_ResolvesPlaySoundW()
    {
        var method = typeof(WinmmActionSoundPlayer.NativeMethods)
            .GetMethod(nameof(WinmmActionSoundPlayer.NativeMethods.PlaySound), BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        var import = method!.GetCustomAttribute<DllImportAttribute>();
        Assert.NotNull(import);
        Assert.Equal("winmm.dll", import!.Value);

        Assert.True(NativeLibrary.TryLoad(import.Value, out var library));
        try
        {
            Assert.True(NativeLibrary.TryGetExport(library, import.EntryPoint!, out _));
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    [Theory]
    [InlineData(ActionFeedbackTone.Off)]
    [InlineData(ActionFeedbackTone.On)]
    [InlineData(ActionFeedbackTone.Error)]
    public void BuildToneWav_ProducesValidPcmWaveHeaderAndAudibleSamples(ActionFeedbackTone tone)
    {
        var wav = ActionFeedbackSound.BuildToneWav(tone);

        Assert.True(wav.Length > 44);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(wav.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4, 4)));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal("fmt ", Encoding.ASCII.GetString(wav, 12, 4));
        Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(16, 4)));
        Assert.Equal((short)1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20, 2)));
        Assert.Equal((short)1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2)));
        Assert.Equal(44100, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4)));
        Assert.Equal("data", Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(wav.Length - 44, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4)));

        var hasNonZeroSample = false;
        for (var i = 44; i + 1 < wav.Length; i += 2)
        {
            if (BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(i, 2)) != 0)
            {
                hasNonZeroSample = true;
                break;
            }
        }

        Assert.True(hasNonZeroSample);
    }

    [Fact]
    public void Classify_MapsOffOnErrorAndIgnoredCasesCorrectly()
    {
        Assert.Equal(
            ActionFeedbackTone.Off,
            ActionFeedbackSound.Classify(
                Completed("mic.off", ActionStatus.Ok, "endpoint-mute", verifiedState: "muted (1/1)")));

        Assert.Equal(
            ActionFeedbackTone.On,
            ActionFeedbackSound.Classify(
                Completed("mic.toggle", ActionStatus.Ok, "endpoint-mute", verifiedState: "unmuted (1/1)")));

        Assert.Equal(
            ActionFeedbackTone.Off,
            ActionFeedbackSound.Classify(
                Completed("camera.off", ActionStatus.Ok, "device-disable", verifiedState: "disabled (1/1)")));

        Assert.Equal(
            ActionFeedbackTone.On,
            ActionFeedbackSound.Classify(
                Completed("wifi.on", ActionStatus.Ok, "device-disable", verifiedState: "enabled (1/1)")));

        Assert.Equal(
            ActionFeedbackTone.Off,
            ActionFeedbackSound.Classify(
                Completed("screen.off", ActionStatus.Ok, "privacy-curtain", verifiedState: "off")));

        Assert.Equal(
            ActionFeedbackTone.On,
            ActionFeedbackSound.Classify(
                Completed("screen.on", ActionStatus.Ok, "privacy-curtain", verifiedState: "on")));

        Assert.Equal(
            ActionFeedbackTone.Error,
            ActionFeedbackSound.Classify(
                Completed("screen.off", ActionStatus.Ok, "privacy-curtain", verifiedState: "off", detail: "Fallback warning")));

        Assert.Equal(
            ActionFeedbackTone.Off,
            ActionFeedbackSound.Classify(
                Completed("obs.privacy.off", ActionStatus.Ok, "obs-ws", verifiedState: "privacy-scene")));

        Assert.Equal(
            ActionFeedbackTone.On,
            ActionFeedbackSound.Classify(
                Completed("obs.privacy.on", ActionStatus.Ok, "obs-ws", verifiedState: "Main Scene")));

        Assert.Equal(
            ActionFeedbackTone.Off,
            ActionFeedbackSound.Classify(
                Completed("panic.all", ActionStatus.Ok, "panic")));

        Assert.Equal(
            ActionFeedbackTone.Off,
            ActionFeedbackSound.Classify(
                Completed("profile.meeting", ActionStatus.Ok, "profile")));

        Assert.Equal(
            ActionFeedbackTone.On,
            ActionFeedbackSound.Classify(
                Completed("panic.restore", ActionStatus.Ok, "recovery-restore", verifiedState: "restored 1")));

        Assert.Equal(
            ActionFeedbackTone.On,
            ActionFeedbackSound.Classify(
                Completed("launch.notepad", ActionStatus.Ok, "launch", verifiedState: "started")));

        Assert.Equal(
            ActionFeedbackTone.Error,
            ActionFeedbackSound.Classify(
                Completed("camera.off", ActionStatus.Failed, "device-disable")));

        Assert.Equal(
            ActionFeedbackTone.Error,
            ActionFeedbackSound.Classify(
                Completed("wifi.off", ActionStatus.Ok, "not-implemented")));

        Assert.Null(
            ActionFeedbackSound.Classify(
                Completed("audio.cue", ActionStatus.Ok, "audio", verifiedState: "playing")));

        Assert.Equal(
            ActionFeedbackTone.Error,
            ActionFeedbackSound.Classify(
                Completed("audio.cue", ActionStatus.Failed, "audio")));

        Assert.Null(
            ActionFeedbackSound.Classify(
                Completed("mic.off", ActionStatus.Failed, "endpoint-mute", failure: ActionFailureKind.SuppressedByRepeatGuard)));

        Assert.Null(
            ActionFeedbackSound.Classify(
                Completed("mic.off", ActionStatus.Ok, "endpoint-mute", verifiedState: "muted", trigger: AppHost.PanicTrigger)));
    }

    [Fact]
    public void Observer_RespectsEnabledToggleAndSwallowsPlayerExceptions()
    {
        var enabled = true;
        var throwOnPlay = false;
        var played = new List<ActionFeedbackTone>();
        var observer = new ActionSoundFeedbackObserver(
            new DelegateSoundPlayer(tone =>
            {
                if (throwOnPlay)
                {
                    throw new InvalidOperationException("simulated failure");
                }

                played.Add(tone);
            }),
            () => enabled);

        observer.OnCompleted(Completed("mic.off", ActionStatus.Ok, "endpoint-mute", verifiedState: "muted"));
        Assert.Equal([ActionFeedbackTone.Off], played);

        enabled = false;
        observer.OnCompleted(Completed("mic.on", ActionStatus.Ok, "endpoint-mute", verifiedState: "unmuted"));
        Assert.Equal([ActionFeedbackTone.Off], played);

        enabled = true;
        throwOnPlay = true;
        observer.OnCompleted(Completed("mic.on", ActionStatus.Ok, "endpoint-mute", verifiedState: "unmuted"));
        Assert.Equal([ActionFeedbackTone.Off], played);
    }

    private sealed class DelegateSoundPlayer(Action<ActionFeedbackTone> onPlay) : IActionSoundPlayer
    {
        public void Play(ActionFeedbackTone tone) => onPlay(tone);
    }
}
