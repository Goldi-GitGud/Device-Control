using System.Diagnostics;
using DeviceControl.App.Windows.Actions.Audio;
using DeviceControl.App.Windows.Actions.Launch;
using DeviceControl.Core.Actions;

namespace DeviceControl.Integration.Windows.LaunchAudio;

internal sealed class TempWorkspace : IDisposable
{
    public TempWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "devicecontrol-m16-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string CreateFile(string name, string content = "test")
    {
        var path = Path.Combine(Root, name);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content);
        return path;
    }

    public string CreateDirectory(string name)
    {
        var path = Path.Combine(Root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    public string PathFor(string name) => Path.Combine(Root, name);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Scratch cleanup is best effort.
        }
    }
}

internal sealed record CapturedLaunch
{
    public required string FileName { get; init; }

    public required bool UseShellExecute { get; init; }

    public required string CommandLine { get; init; }

    public required IReadOnlyList<string> ArgumentList { get; init; }

    public required string WorkingDirectory { get; init; }
}

internal sealed class FakeProcessLauncher : IProcessLauncher
{
    public List<CapturedLaunch> Launches { get; } = new();

    public ProcessLaunchResult Result { get; set; } = ProcessLaunchResult.Started(4242);

    public ProcessLaunchResult Start(ProcessStartInfo startInfo)
    {
        Launches.Add(new CapturedLaunch
        {
            FileName = startInfo.FileName,
            UseShellExecute = startInfo.UseShellExecute,
            CommandLine = startInfo.Arguments,
            ArgumentList = startInfo.ArgumentList.ToArray(),
            WorkingDirectory = startInfo.WorkingDirectory,
        });

        return Result;
    }
}

internal sealed class FakeAudioPlayer : IAudioPlayer
{
    public List<string> Calls { get; } = new();

    public bool PlayResult { get; set; } = true;

    public bool ThrowOnPlay { get; set; }

    public int LastError { get; set; }

    public void Stop() => Calls.Add("stop");

    public bool TryPlay(string filePath)
    {
        Calls.Add("play:" + filePath);

        if (ThrowOnPlay)
        {
            throw new InvalidOperationException("audio device unavailable");
        }

        return PlayResult;
    }
}

internal static class ActionContexts
{
    public static ActionContext For(string actionId) => new()
    {
        ActionId = actionId,
        DeviceKey = actionId,
        Layer = ActionLayer.UserSession,
        Trigger = "test",
    };
}
