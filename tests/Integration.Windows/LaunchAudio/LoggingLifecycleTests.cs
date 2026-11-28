using System.Text;
using DeviceControl.App.Windows.Logging;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Integration.Windows.LaunchAudio;

/// <summary>
/// Lifecycle lines are evidence, not noise: raising the level (including the reload that raises
/// it, before its own line is written) must not drop startup, reload, or shutdown lines.
/// </summary>
public sealed class LoggingLifecycleTests : IDisposable
{
    private readonly TempWorkspace workspace = new();

    public void Dispose() => workspace.Dispose();

    [Fact]
    public void ReloadLine_AppearsAfterApplySettingsRaisesTheLevelToError()
    {
        using var log = LoggingFactory.Create(
            new ConfigLogging { Level = ConfigLogLevel.Info },
            workspace.PathFor("logs"));

        // This is the AppHost order: apply the new level, then write the reload line.
        log.ApplySettings(new ConfigLogging { Level = ConfigLogLevel.Error });
        log.WriteReload(3, hotkeysRunning: true);
        log.Logger.Flush();

        var text = ReadAllText(log.FilePath);

        Assert.Contains("\"event\":\"reload\"", text, StringComparison.Ordinal);
        Assert.Contains("log level: error", text, StringComparison.Ordinal);
        Assert.Contains("configured triggers: 3", text, StringComparison.Ordinal);
        Assert.Contains("hotkeys running: yes", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReloadLine_SaysHotkeysAreNotRunningWhenTheListenerFailed()
    {
        using var log = LoggingFactory.Create(
            new ConfigLogging { Level = ConfigLogLevel.Info },
            workspace.PathFor("logs"));

        log.WriteReload(3, hotkeysRunning: false);
        log.Logger.Flush();

        var text = ReadAllText(log.FilePath);

        Assert.Contains("hotkeys running: no", text, StringComparison.Ordinal);
        Assert.DoesNotContain("active hotkeys", text, StringComparison.Ordinal);
    }

    [Fact]
    public void StartupAndShutdownLines_AreWrittenEvenWhenLevelIsOff()
    {
        using var log = LoggingFactory.Create(
            new ConfigLogging { Level = ConfigLogLevel.Off },
            workspace.PathFor("logs"));

        log.WriteStartup();
        log.Shutdown();

        var text = ReadAllText(log.FilePath);

        Assert.Contains("\"event\":\"startup\"", text, StringComparison.Ordinal);
        Assert.Contains("\"event\":\"shutdown\"", text, StringComparison.Ordinal);
        Assert.Contains("log level: off", text, StringComparison.Ordinal);
    }

    private static string ReadAllText(string path)
    {
        // The sink keeps the file open for append; read with the same sharing mode.
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
