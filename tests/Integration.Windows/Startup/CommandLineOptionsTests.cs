using DeviceControl.App.Windows.Startup;
using Xunit;

namespace DeviceControl.Integration.Windows.Startup;

/// <summary>
/// The two one-shot flags must never be confused: <c>--shutdown</c> stops the app and
/// <c>--restore</c> asks the service to undo, and neither creates a tray.
/// </summary>
public sealed class CommandLineOptionsTests
{
    [Fact]
    public void Restore_IsRecognised()
    {
        var options = CommandLineOptions.Parse(["--restore"]);

        Assert.True(options.RestoreRequested);
        Assert.False(options.ShutdownRequested);
        Assert.Null(options.Error);
    }

    [Fact]
    public void ShutdownWinsWhenBothOneShotFlagsArePresent()
    {
        var options = CommandLineOptions.Parse(["--restore", "--shutdown"]);

        Assert.True(options.ShutdownRequested);
        Assert.False(options.RestoreRequested);
    }

    [Fact]
    public void Restore_StillParsesTheConfigurationPath()
    {
        var options = CommandLineOptions.Parse(["--config=C:\\custom.json", "--restore"]);

        Assert.True(options.RestoreRequested);
        Assert.Equal("C:\\custom.json", options.ConfigPath);
    }

    [Fact]
    public void NoFlags_RequestsNeitherCommand()
    {
        var options = CommandLineOptions.Parse([]);

        Assert.False(options.RestoreRequested);
        Assert.False(options.ShutdownRequested);
        Assert.Equal(AppPaths.DefaultConfigPath, options.ConfigPath);
    }
}
