namespace DeviceControl.App.Windows.Actions;

internal static class ActionTargetPath
{
    public static bool IsFullyQualifiedFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            return false;
        }

        if (Path.EndsInDirectorySeparator(path))
        {
            return false;
        }

        return !IsDevicePath(path);
    }

    public static bool TryNormalize(string path, out string normalizedPath, out string fileName, out bool ambiguous)
    {
        normalizedPath = path;
        fileName = string.Empty;
        ambiguous = false;

        try
        {
            // Inspect the configured final segment before GetFullPath, because .NET already
            // trims trailing dots and spaces there and the ambiguity would be lost.
            var configuredName = Path.GetFileName(path);
            var trimmedName = configuredName.TrimEnd('.', ' ');
            var hadTrailingPadding = configuredName.Length != trimmedName.Length;

            if (trimmedName.Length == 0)
            {
                ambiguous = true;
                return false;
            }

            if (hadTrailingPadding && Path.GetExtension(trimmedName).Length == 0)
            {
                // A trailing dot or space is gone after Windows normalisation and no extension
                // remains, so we cannot tell whether this is a document or a disguised script.
                ambiguous = true;
                return false;
            }

            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(fullPath) ?? string.Empty;

            fileName = trimmedName;
            normalizedPath = directory.Length == 0
                ? trimmedName
                : Path.Combine(directory, trimmedName);
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }

    private static bool IsDevicePath(string path) =>
        path.StartsWith(@"\\.\", StringComparison.Ordinal)
        || path.StartsWith(@"\\?\GLOBALROOT", StringComparison.OrdinalIgnoreCase);
}
