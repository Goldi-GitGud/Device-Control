using DeviceControl.Core.Logging;
using Xunit;

namespace DeviceControl.Core.Tests.Logging;

public sealed class StructuredLoggerTests
{
    [Fact]
    public void MessageEntriesCarryTimestampEventAndLevel()
    {
        var sink = new RecordingLogSink();
        var time = new FixedTimeProvider(LogEntries.FixedTimestamp);
        var logger = new StructuredLogger(sink, LogLevel.Trace, time);

        logger.Info("started", "startup");

        var entry = Assert.Single(sink.Entries);
        Assert.Equal(LogEntries.FixedTimestamp, entry.Timestamp);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal("startup", entry.Event);
        Assert.Equal("started", entry.Message);
    }

    [Fact]
    public void ExplicitEntryIsWrittenOnlyWhenItsLevelPasses()
    {
        var sink = new RecordingLogSink();
        var logger = new StructuredLogger(sink, LogLevel.Information);

        logger.Log(new LogEntry
        {
            Timestamp = LogEntries.FixedTimestamp,
            Level = LogLevel.Debug,
            Message = "dropped",
        });

        logger.Log(new LogEntry
        {
            Timestamp = LogEntries.FixedTimestamp,
            Level = LogLevel.Information,
            Message = "kept",
        });

        var entry = Assert.Single(sink.Entries);
        Assert.Equal("kept", entry.Message);
    }

    [Fact]
    public void FlushIsForwardedToTheSink()
    {
        var sink = new RecordingLogSink();
        var logger = new StructuredLogger(sink);

        logger.Flush();

        Assert.Equal(1, sink.FlushCount);
    }

    [Fact]
    public void DisposeFlushesAndDisposesTheSinkOnce()
    {
        var sink = new RecordingLogSink();
        var logger = new StructuredLogger(sink);

        logger.Dispose();
        logger.Dispose();

        Assert.True(sink.Disposed);
        Assert.Equal(1, sink.FlushCount);
    }

    [Fact]
    public void ThrowingSinkDoesNotBreakTheCaller()
    {
        var logger = new StructuredLogger(new ThrowingLogSink(), LogLevel.Trace);

        // Logging is best effort: a broken sink must not escape into dispatch or shutdown.
        logger.Info("message");
        logger.Log(new LogEntry
        {
            Timestamp = LogEntries.FixedTimestamp,
            Level = LogLevel.Error,
            Message = "message",
        });
        logger.Flush();
        logger.Dispose();
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;

        public FixedTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;
    }
}
