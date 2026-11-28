using DeviceControl.Core.Logging;
using Xunit;

namespace DeviceControl.Core.Tests.Logging;

/// <summary>
/// The app writes one log per run; these tests pin the rule that keeps that directory bounded
/// without deleting the new run's file, other products' files, or the newest evidence.
/// </summary>
public sealed class LogRetentionTests
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    [Fact]
    public void OldFilesAreDeletedAndRecentFilesAreKept()
    {
        using var directory = new TempDirectory();
        var oldOne = directory.Write("app-1.log", DateTimeOffset.UtcNow.AddDays(-40));
        var oldTwo = directory.Write("app-2.log", DateTimeOffset.UtcNow.AddDays(-31));
        var recent = directory.Write("app-3.log", DateTimeOffset.UtcNow.AddDays(-1));

        var deleted = LogRetention.Clean(directory.Path, "app-*.log*", keepNewest: 0);

        Assert.Equal(2, deleted);
        Assert.False(File.Exists(oldOne));
        Assert.False(File.Exists(oldTwo));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public void TheNewestFilesAreKeptEvenWhenEveryFileIsOld()
    {
        using var directory = new TempDirectory();
        for (var index = 0; index < 25; index++)
        {
            directory.Write("app-" + index + ".log", DateTimeOffset.UtcNow.AddDays(-60));
        }

        var deleted = LogRetention.Clean(directory.Path, "app-*.log*");

        Assert.Equal(5, deleted);
        Assert.Equal(20, Directory.GetFiles(directory.Path, "app-*.log*").Length);
    }

    [Fact]
    public void FilesThisPatternDoesNotMatchAreNeverTouched()
    {
        using var directory = new TempDirectory();
        var matching = directory.Write("app-7.log", DateTimeOffset.UtcNow.AddDays(-90));
        var service = directory.Write("service.log", DateTimeOffset.UtcNow.AddDays(-90));
        var diagnostics = directory.Write("tray-diagnostics.log", DateTimeOffset.UtcNow.AddDays(-90));
        var config = directory.Write("config.json", DateTimeOffset.UtcNow.AddDays(-90));

        var deleted = LogRetention.Clean(directory.Path, "app-*.log*", keepNewest: 0);

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(matching));
        Assert.True(File.Exists(service));
        Assert.True(File.Exists(diagnostics));
        Assert.True(File.Exists(config));
    }

    [Fact]
    public void TheCurrentRunFileIsNeverDeleted()
    {
        using var directory = new TempDirectory();
        var current = directory.Write("app-42.log", DateTimeOffset.UtcNow.AddDays(-120));

        var deleted = LogRetention.Clean(
            directory.Path,
            "app-*.log*",
            keepPath: current,
            keepNewest: 0);

        Assert.Equal(0, deleted);
        Assert.True(File.Exists(current));
    }

    [Fact]
    public void RotatedArchivesAreSubjectToTheSameRule()
    {
        using var directory = new TempDirectory();
        var archive = directory.Write("app-9.log.1", DateTimeOffset.UtcNow.AddDays(-45));
        var current = directory.Write("app-9.log", DateTimeOffset.UtcNow);

        var deleted = LogRetention.Clean(directory.Path, "app-*.log*", keepNewest: 0);

        Assert.Equal(1, deleted);
        Assert.False(File.Exists(archive));
        Assert.True(File.Exists(current));
    }

    [Fact]
    public void AMissingDirectoryIsNotAnError()
    {
        var missing = Path.Combine(
            Path.GetTempPath(),
            "DeviceControl.missing." + Guid.NewGuid().ToString("N"));

        Assert.Equal(0, LogRetention.Clean(missing, "app-*.log*"));
    }

    [Fact]
    public void AFileLockedByAnotherRunStaysAndIsNotCounted()
    {
        using var directory = new TempDirectory();
        var locked = directory.Write("app-5.log", DateTimeOffset.UtcNow.AddDays(-60));
        var other = directory.Write("app-6.log", DateTimeOffset.UtcNow.AddDays(-60));

        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var deleted = LogRetention.Clean(
                directory.Path,
                "app-*.log*",
                keepNewest: 0,
                now: DateTimeOffset.UtcNow);
            Assert.Equal(1, deleted);
        }

        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(other));
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "DeviceControl.logretention." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(string name, DateTimeOffset lastWrite)
        {
            var full = System.IO.Path.Combine(Path, name);
            File.WriteAllText(full, "{}");
            File.SetLastWriteTimeUtc(full, lastWrite.UtcDateTime);
            return full;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
