using System.Text.Json;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Core.Tests.Logging;

public sealed class LogLevelTests
{
    [Theory]
    [InlineData(ConfigLogLevel.Trace, LogLevel.Trace)]
    [InlineData(ConfigLogLevel.Debug, LogLevel.Debug)]
    [InlineData(ConfigLogLevel.Info, LogLevel.Information)]
    [InlineData(ConfigLogLevel.Warn, LogLevel.Warning)]
    [InlineData(ConfigLogLevel.Error, LogLevel.Error)]
    [InlineData(ConfigLogLevel.Off, LogLevel.Off)]
    public void ConfigLevelsMapToLogLevels(ConfigLogLevel configured, LogLevel expected)
    {
        Assert.Equal(expected, LogLevels.FromConfig(configured));
    }

    [Theory]
    [InlineData(LogLevel.Trace, "trace")]
    [InlineData(LogLevel.Debug, "debug")]
    [InlineData(LogLevel.Information, "info")]
    [InlineData(LogLevel.Warning, "warn")]
    [InlineData(LogLevel.Error, "error")]
    [InlineData(LogLevel.Off, "off")]
    public void DefinedLevelsHaveTheirWireNames(LogLevel level, string expected)
    {
        Assert.Equal(expected, LogLevels.ToWireName(level));
    }

    [Fact]
    public void UndefinedLevelThrowsInsteadOfClaimingInfo()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => LogLevels.ToWireName((LogLevel)42));

        Assert.Equal("level", exception.ParamName);
    }

    [Fact]
    public void WarningLevelSerializesAsWarn()
    {
        var json = LogJson.Serialize(new LogEntry
        {
            Timestamp = LogEntries.FixedTimestamp,
            Level = LogLevel.Warning,
            Message = "partial",
        });

        using var document = JsonDocument.Parse(json);
        Assert.Equal("warn", document.RootElement.GetProperty("level").GetString());
    }

    [Fact]
    public void FilteringFromConfigDropsEntriesBelowTheConfiguredLevel()
    {
        var sink = new RecordingLogSink();
        var logger = new StructuredLogger(sink, LogLevels.FromConfig(ConfigLogLevel.Warn));

        logger.Debug("debug is dropped");
        logger.Info("info is dropped");
        logger.Warning("warning is kept");
        logger.Error("error is kept");

        Assert.Equal(2, sink.Entries.Count);
        Assert.Equal(LogLevel.Warning, sink.Entries[0].Level);
        Assert.Equal(LogLevel.Error, sink.Entries[1].Level);
    }

    [Fact]
    public void OffDropsEveryEntry()
    {
        var sink = new RecordingLogSink();
        var logger = new StructuredLogger(sink, LogLevels.FromConfig(ConfigLogLevel.Off));

        logger.Trace("t");
        logger.Debug("d");
        logger.Info("i");
        logger.Warning("w");
        logger.Error("e");

        Assert.Empty(sink.Entries);
        Assert.False(logger.IsEnabled(LogLevel.Error));
    }

    [Fact]
    public void ReloadStyleLevelChangeAppliesToSubsequentEntries()
    {
        var sink = new RecordingLogSink();
        var logger = new StructuredLogger(sink, LogLevels.FromConfig(ConfigLogLevel.Info));

        logger.Info("before reload");
        Assert.Single(sink.Entries);

        // This is what a successful config reload does: same file, new filter.
        logger.MinimumLevel = LogLevels.FromConfig(ConfigLogLevel.Error);

        logger.Info("after reload");
        logger.Warning("also dropped");
        logger.Error("kept");

        Assert.Equal(2, sink.Entries.Count);
        Assert.Equal("before reload", sink.Entries[0].Message);
        Assert.Equal(LogLevel.Error, sink.Entries[1].Level);
        Assert.Equal("kept", sink.Entries[1].Message);
    }
}
