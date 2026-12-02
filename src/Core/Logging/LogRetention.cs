namespace DeviceControl.Core.Logging;

public static class LogRetention
{
    public static readonly TimeSpan DefaultMaxAge = TimeSpan.FromDays(30);

    public const int DefaultKeepNewest = 20;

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
