using DeviceControl.App.Windows.Startup;
using Xunit;

namespace DeviceControl.Integration.Windows.Startup;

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
        Assert.False(options.PortableRequested);
        Assert.Equal(AppPaths.DefaultConfigPath, options.ConfigPath);
    }

    [Theory]
    [InlineData("--portable")]
    [InlineData("--PORTABLE")]
    public void PortableFlag_SetsPortableRequestedWithoutError(string flag)
    {
        var options = CommandLineOptions.Parse([flag]);

        Assert.True(options.PortableRequested);
        Assert.Null(options.Error);
    }

    [Fact]
    public void PortableFlag_CombinesWithConfigPath()
    {
        var options = CommandLineOptions.Parse(["--portable", "--config", @"C:\portable\config.json"]);

        Assert.True(options.PortableRequested);
        Assert.Equal(@"C:\portable\config.json", options.ConfigPath);
        Assert.Null(options.Error);
    }

    [Fact]
    public void PortableFlag_IsNotTriggeredByConfigPathValue()
    {
        var options = CommandLineOptions.Parse(["--config", "--portable"]);

        Assert.False(options.PortableRequested);
        Assert.Equal("--portable", options.ConfigPath);
        Assert.Null(options.Error);
    }
}
