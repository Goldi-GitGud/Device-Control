namespace DeviceControl.Core.Logging;

/// <summary>
/// Age- and count-based cleanup for per-process log files.
/// </summary>
/// <remarks>
/// <para>
/// The tray app writes one <c>app-&lt;pid&gt;.log</c> per run, and <see cref="FileLogSink"/>
/// bounds each file but not the number of files. Left alone, the directory grows by one file per
/// start forever. This cleanup runs once at startup, before the new file is opened.
/// </para>
/// <para>
/// It is deliberately conservative: only files matching the caller's pattern are considered, the
/// newest <see cref="DefaultKeepNewest"/> files are always kept, and the current process's file is
/// never touched. Every failure is ignored, because log housekeeping must never stop the app from
/// starting. The deleted count is returned so a caller can log it.
/// </para>
/// </remarks>
public static class LogRetention
{
    /// <summary>Files older than this are eligible for deletion.</summary>
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(30);

    /// <summary>The newest files are always kept, regardless of age.</summary>
    public const int DefaultKeepNewest = 20;

    /// <summary>
    /// Deletes matching files older than <paramref name="maxAge"/>, keeping the newest
    /// <paramref name="keepNewest"/> and <paramref name="keepPath"/>.
    /// </summary>
    /// <param name="directory">Log directory; a missing directory deletes nothing.</param>
    /// <param name="searchPattern">
    /// File pattern, for example <c>app-*.log*</c> so rotated archives are included.
    /// </param>
    /// <param name="keepPath">Full path that must never be deleted, normally the current log.</param>
    /// <param name="maxAge">Age threshold; null uses <see cref="DefaultMaxAge"/>.</param>
    /// <param name="keepNewest">Number of newest matching files to keep; null uses the default.</param>
    /// <param name="now">Clock override for tests; null uses the current UTC time.</param>
    /// <returns>Number of files deleted.</returns>
    public static int Clean(
        string directory,
        string searchPattern,
        string? keepPath = null,
        TimeSpan? maxAge = null,
        int? keepNewest = null,
        DateTimeOffset? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(searchPattern);

        var age = maxAge ?? DefaultMaxAge;
        var keep = Math.Max(0, keepNewest ?? DefaultKeepNewest);
        var cutoff = (now ?? DateTimeOffset.UtcNow) - age;

        IReadOnlyList<FileInfo> files;
        try
        {
            if (!Directory.Exists(directory))
            {
                return 0;
            }

            files = new DirectoryInfo(directory)
                .EnumerateFiles(searchPattern, SearchOption.TopDirectoryOnly)
                .Where(file => !IsKeepPath(file, keepPath))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        var deleted = 0;
        for (var index = keep; index < files.Count; index++)
        {
            var file = files[index];
            if (file.LastWriteTimeUtc >= cutoff.UtcDateTime)
            {
                continue;
            }

            try
            {
                file.Delete();
                deleted++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A file in use by another instance stays; a later run retries.
            }
        }

        return deleted;
    }

    private static bool IsKeepPath(FileInfo file, string? keepPath)
    {
        if (string.IsNullOrWhiteSpace(keepPath))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(file.FullName),
                Path.GetFullPath(keepPath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
