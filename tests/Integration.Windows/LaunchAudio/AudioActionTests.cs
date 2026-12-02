using DeviceControl.App.Windows.Actions.Audio;
using DeviceControl.Core.Actions;
using Xunit;

namespace DeviceControl.Integration.Windows.LaunchAudio;

public sealed class AudioActionTests : IDisposable
{
    private readonly TempWorkspace workspace = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public async Task Overlap_StopsThePreviousSoundBeforeStartingTheNext()
    {
        var first = workspace.CreateFile("first.wav", "RIFF");
        var second = workspace.CreateFile("second.wav", "RIFF");
        var player = new FakeAudioPlayer();
        var gate = new object();

        var firstResult = await new AudioActionHandler(first, player, gate).ExecuteAsync(
            ActionContexts.For("audio.first"),
            CancellationToken.None);
        var secondResult = await new AudioActionHandler(second, player, gate).ExecuteAsync(
            ActionContexts.For("audio.second"),
            CancellationToken.None);

        Assert.Equal(
            new[] { "stop", "play:" + first, "stop", "play:" + second },
            player.Calls);

        Assert.Equal(ActionStatus.Ok, firstResult.Status);
        Assert.Equal(ActionStatus.Ok, secondResult.Status);
        Assert.Equal("playing " + first + " (async accepted)", firstResult.VerifiedState);
        Assert.Equal("playing " + second + " (async accepted)", secondResult.VerifiedState);
    }

    [Fact]
    public async Task TwoHandlersSharingAGate_NeverStartTwoSoundsInARow()
    {
        var first = workspace.CreateFile("first.wav", "RIFF");
        var second = workspace.CreateFile("second.wav", "RIFF");
        var player = new FakeAudioPlayer();
        var gate = new object();

        var firstHandler = new AudioActionHandler(first, player, gate);
        var secondHandler = new AudioActionHandler(second, player, gate);

        await firstHandler.ExecuteAsync(ActionContexts.For("audio.first"), CancellationToken.None);
        await secondHandler.ExecuteAsync(ActionContexts.For("audio.second"), CancellationToken.None);

        // Every play is immediately preceded by a stop, so the two sounds cannot mix.
        for (var index = 0; index < player.Calls.Count; index++)
        {
            if (player.Calls[index].StartsWith("play:", StringComparison.Ordinal))
            {
                Assert.True(index > 0, "the first call must be a stop");
                Assert.Equal("stop", player.Calls[index - 1]);
            }
        }
    }

    [Fact]
    public async Task MissingFile_FailsWithoutPlaying()
    {
        var missing = workspace.PathFor("missing.wav");
        var player = new FakeAudioPlayer();
        var handler = new AudioActionHandler(missing, player, new object());

        var result = await handler.ExecuteAsync(
            ActionContexts.For("audio.missing"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("not found", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.VerifiedState);
        Assert.Empty(player.Calls);
    }

    [Theory]
    [InlineData("clip.mp3")]
    [InlineData("clip.m4a")]
    [InlineData("clip.aac")]
    [InlineData("clip.wma")]
    [InlineData("clip.flac")]
    public async Task SupportedCompressedFormats_AreAcceptedAndForwardedToPlayer(string fileName)
    {
        var file = workspace.CreateFile(fileName, "stub audio payload");
        var player = new FakeAudioPlayer();
        var handler = new AudioActionHandler(file, player, new object());

        var result = await handler.ExecuteAsync(
            ActionContexts.For("audio.clip"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Ok, result.Status);
        Assert.Equal("playing " + file + " (async accepted)", result.VerifiedState);
        Assert.Equal(new[] { "stop", "play:" + file }, player.Calls);
    }

    [Fact]
    public async Task UnsupportedExtension_FailsWithFormatError()
    {
        var file = workspace.CreateFile("notes.txt", "not audio");
        var player = new FakeAudioPlayer();
        var handler = new AudioActionHandler(file, player, new object());

        var result = await handler.ExecuteAsync(
            ActionContexts.For("audio.notes"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("Unsupported audio format", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(player.Calls);
    }

    [Fact]
    public async Task PlayerFailure_SurfacesAsFailed()
    {
        var file = workspace.CreateFile("ding.wav", "RIFF");
        var player = new FakeAudioPlayer { PlayResult = false };
        var handler = new AudioActionHandler(file, player, new object());

        var result = await handler.ExecuteAsync(
            ActionContexts.For("audio.ding"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("could not be played", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.VerifiedState);
        Assert.Equal(new[] { "stop", "play:" + file }, player.Calls);
    }

    [Fact]
    public async Task PlayerException_SurfacesAsFailedWithoutThrowing()
    {
        var file = workspace.CreateFile("ding.wav", "RIFF");
        var player = new FakeAudioPlayer { ThrowOnPlay = true };
        var handler = new AudioActionHandler(file, player, new object());

        var result = await handler.ExecuteAsync(
            ActionContexts.For("audio.ding"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("audio device unavailable", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Null(result.VerifiedState);
    }

    [Fact]
    public async Task RelativePath_IsRejected()
    {
        var player = new FakeAudioPlayer();
        var handler = new AudioActionHandler(@"sounds\ding.wav", player, new object());

        var result = await handler.ExecuteAsync(
            ActionContexts.For("audio.relative"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("absolute path", result.Message!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(player.Calls);
    }

    [Theory]
    [InlineData(@"C:ding.wav")]
    [InlineData(@"\ding.wav")]
    [InlineData(@"\\.\C:\sounds\ding.wav")]
    [InlineData(@"C:\sounds\ding.wav\")]
    public async Task NonFullyQualifiedAndDevicePaths_AreRejected(string path)
    {
        var player = new FakeAudioPlayer();
        var handler = new AudioActionHandler(path, player, new object());

        var result = await handler.ExecuteAsync(
            ActionContexts.For("audio.invalid"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("absolute path", result.Message!, StringComparison.OrdinalIgnoreCase);

        // Nothing reached the player, so no file was opened and no sound was queued.
        Assert.Empty(player.Calls);
    }

    [Fact]
    public async Task PlayerFailureDetail_CarriesTheWin32Error()
    {
        var file = workspace.CreateFile("ding.wav", "RIFF");
        var player = new FakeAudioPlayer { PlayResult = false, LastError = 2 };
        var handler = new AudioActionHandler(file, player, new object());

        var result = await handler.ExecuteAsync(
            ActionContexts.For("audio.ding"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("Win32 error 2", result.Detail!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmptyFileConfiguration_IsRejected()
    {
        var player = new FakeAudioPlayer();
        var handler = new AudioActionHandler(null, player, new object());

        var result = await handler.ExecuteAsync(
            ActionContexts.For("audio.empty"),
            CancellationToken.None);

        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Empty(player.Calls);
    }

    [Fact]
    public async Task CancelledRequest_DoesNotPlay()
    {
        var file = workspace.CreateFile("ding.wav", "RIFF");
        var player = new FakeAudioPlayer();
        var handler = new AudioActionHandler(file, player, new object());

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            handler.ExecuteAsync(ActionContexts.For("audio.ding"), cancellation.Token).AsTask());

        Assert.Empty(player.Calls);
    }
}
