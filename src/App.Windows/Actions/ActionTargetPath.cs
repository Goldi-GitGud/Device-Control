namespace DeviceControl.App.Windows.Actions;

/// <summary>
/// Path rules shared by the launch and audio action handlers.
/// </summary>
/// <remarks>
/// <para>
/// These rules mirror <c>ConfigValidator</c> so a path accepted by validation is also accepted
/// at invocation time, and vice versa. Rooted is not enough: <c>C:foo.exe</c> and
/// <c>\foo.exe</c> resolve against the process working directory, which is <c>System32</c>
/// when the tray starts from the Run key.
/// </para>
/// <para>
/// Windows also normalises away trailing dots and spaces before resolving a name. The launch
/// handler therefore classifies the normalised name, not the configured string, so
/// <c>evil.bat.</c> cannot slip past the shell-script blocklist as a "document".
/// </para>
/// </remarks>
internal static class ActionTargetPath
{
    /// <summary>
    /// True when <paramref name="path"/> is a fully qualified file path: not drive-relative,
    /// not a directory (no trailing separator), and not a DOS device path.
    /// </summary>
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

    /// <summary>
    /// Normalises the final segment of a fully qualified path the way Windows will before it
    /// resolves the name: trailing dots and spaces are removed.
    /// </summary>
    /// <param name="path">A path already accepted by <see cref="IsFullyQualifiedFile"/>.</param>
    /// <param name="normalizedPath">The full path with the normalised final segment.</param>
    /// <param name="fileName">The normalised final segment, used for extension classification.</param>
    /// <param name="ambiguous">
    /// True when trailing dots or spaces were present and nothing recognisable is left, so the
    /// effective target cannot be classified safely.
    /// </param>
    /// <returns>False when the path cannot be normalised at all.</returns>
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
