using DeviceControl.App.Windows.Actions.Audio;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Hotkeys;
using Xunit;

namespace DeviceControl.Integration.Windows.Acceptance;

/// <summary>
/// M1 exit criterion: one bound hotkey plays a sound. The audio device is replaced by a
/// recording double so the acceptance run is silent, but the handler, the dispatcher and
/// the raw input provider are the real ones.
/// </summary>
[Collection(AcceptanceCollection.Name)]
public sealed class HotkeyAudioAcceptanceTests
{
    [Fact]
    public async Task BoundHotkey_PlaysTheConfiguredFile_AfterStoppingThePreviousSound()
    {
        using var workspace = new TempDirectory("audio");
        var wavePath = workspace.WriteFile("ding.wav", AcceptanceSupport.SilentWav());
        var configPath = workspace.PathFor("config.json");
        AcceptanceConfig.Write(
            configPath,
            AcceptanceConfig.WithTrigger(
                AcceptanceConfig.AudioAction("audio.ding", wavePath),
                "Ctrl+Alt+M"));

        var player = new RecordingAudioPlayer();
        using var harness = AcceptanceHost.Create(
            configPath,
            registry => registry.Register(
                "audio.ding",
                new AudioActionHandler(wavePath, player)));

        var started = harness.Host.Start();
        Assert.True(
            started.Success,
            "AppHost.Start() failed: " + AcceptanceSupport.DescribeErrors(started.Errors));

        // A different combo must do nothing: the sound belongs to the bound combo only.
        Assert.False(
            harness.PressCtrlAlt(SyntheticKeys.VkK, SyntheticKeys.MakeK),
            "Ctrl+Alt+K is not bound in this configuration, so the provider must not fire.");
        Assert.Empty(player.Calls);

        var fired = harness.PressCtrlAlt(SyntheticKeys.VkM, SyntheticKeys.MakeM);
        Assert.True(
            fired,
            "feeding a synthesized Ctrl+Alt+M key-down through ProcessRawInputBuffer must fire the audio binding.");

        var completed = await harness.WaitForCompletionAsync("audio.ding");
        var result = completed.Result;

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal(AudioActionHandler.MechanismName, result.Mechanism);
        Assert.Equal(AppHost.HotkeyTrigger, completed.Trigger);
        Assert.Equal(ActionLayer.UserSession, completed.Layer);
        Assert.Equal(
            HotkeyParser.Parse("Ctrl+Alt+M"),
            Assert.Single(harness.PressedCombos));

        // Stop-then-play contract: exactly one play, immediately preceded by a stop.
        var calls = player.Calls;
        Assert.Equal(2, calls.Count);
        Assert.Equal("stop", calls[0]);
        Assert.Equal("play:" + wavePath, calls[1]);
        Assert.Contains("playing ", result.VerifiedState!, StringComparison.Ordinal);
    }
}
