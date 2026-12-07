using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Ui.Theme;

namespace DeviceControl.App.Windows.Actions.Screen;

public sealed record PrivacyCurtainVisualOptions(
    string? ImagePath,
    CurtainImageScaleMode ScaleMode,
    CurtainMonitorScope MonitorScope = CurtainMonitorScope.AllMonitors,
    bool PlayVideoAudio = false)
{
    public static PrivacyCurtainVisualOptions DefaultBlack { get; } =
        new(null, CurtainImageScaleMode.Fit, CurtainMonitorScope.AllMonitors, false);

    public static PrivacyCurtainVisualOptions LoadFromThemePath(string themePath)
    {
        try
        {
            var result = UiThemeStore.LoadOrDefault(themePath);
            return new PrivacyCurtainVisualOptions(
                result.Theme.CurtainImagePath,
                result.Theme.CurtainImageScaleMode,
                result.Theme.CurtainMonitorScope,
                result.Theme.CurtainVideoPlayAudio);
        }
        catch (Exception)
        {
            return DefaultBlack;
        }
    }
}

public sealed class CurtainImageInstance : IDisposable
{
    private readonly MemoryStream stream;
    private int disposed;

    internal CurtainImageInstance(Image image, MemoryStream stream)
    {
        Image = image ?? throw new ArgumentNullException(nameof(image));
        this.stream = stream ?? throw new ArgumentNullException(nameof(stream));
    }

    public Image Image { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        try
        {
            Image.Dispose();
        }
        finally
        {
            // Dispose the backing stream only after GDI+ releases the Image handle.
            stream.Dispose();
        }
    }
}

public sealed class LoadedCurtainImageData
{
    private readonly byte[] bytes;

    internal LoadedCurtainImageData(byte[] bytes, Size pixelSize, bool isAnimated)
    {
        this.bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
        PixelSize = pixelSize;
        IsAnimated = isAnimated;
    }

    public Size PixelSize { get; }

    public bool IsAnimated { get; }

    public int ByteLength => bytes.Length;

    public CurtainImageInstance CreateIndependentInstance()
    {
        // Keep one dedicated MemoryStream + Image per monitor so animated GIFs never share a GDI+ stream.
        var stream = new MemoryStream(bytes, writable: false);
        try
        {
            var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
            return new CurtainImageInstance(image, stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}

public sealed record CurtainImageLoadResult(
    LoadedCurtainImageData? Data,
    string? ErrorMessage)
{
    public bool HasImage => Data is not null;
}

public sealed record CurtainVideoValidationResult(
    string? NormalizedPath,
    string? ErrorMessage)
{
    public bool IsValid => !string.IsNullOrWhiteSpace(NormalizedPath) && ErrorMessage is null;
}

public static class PrivacyCurtainImageLoader
{
    public const int MaxImageBytes = 25 * 1024 * 1024;
    public const long MaxVideoBytes = 250L * 1024 * 1024;

    private static readonly HashSet<string> SupportedExtensionSet = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".jpg",
        ".jpeg",
        ".bmp",
        ".gif",
    };

    private static readonly HashSet<string> SupportedVideoExtensionSet = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4",
        ".webm",
    };

    public static IReadOnlyCollection<string> SupportedExtensions => SupportedExtensionSet;

    public static IReadOnlyCollection<string> SupportedVideoExtensions => SupportedVideoExtensionSet;

    public static bool IsSupportedExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var extension = Path.GetExtension(path.Trim());
        return SupportedExtensionSet.Contains(extension);
    }

    public static bool IsSupportedVideoExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var extension = Path.GetExtension(path.Trim());
        return SupportedVideoExtensionSet.Contains(extension);
    }

    public static bool IsSupportedMediaExtension(string? path) =>
        IsSupportedExtension(path) || IsSupportedVideoExtension(path);

    public static CurtainVideoValidationResult TryValidateVideo(string? videoPath, Action<string>? diagnostics = null)
    {
        if (string.IsNullOrWhiteSpace(videoPath))
        {
            return new CurtainVideoValidationResult(null, null);
        }

        var trimmed = videoPath.Trim();
        if (trimmed.IndexOf('\0') >= 0
            || trimmed.StartsWith(@"\\", StringComparison.Ordinal)
            || trimmed.StartsWith("//", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(trimmed))
        {
            const string pathError = "Privacy Curtain video must be a local file path (network paths are not supported).";
            diagnostics?.Invoke($"privacy curtain video fallback to black ({pathError})");
            return new CurtainVideoValidationResult(null, pathError);
        }

        if (!IsSupportedVideoExtension(trimmed))
        {
            const string formatError = "Unsupported video format. Choose an MP4 or WebM file.";
            diagnostics?.Invoke($"privacy curtain video fallback to black ({formatError})");
            return new CurtainVideoValidationResult(null, formatError);
        }

        if (!File.Exists(trimmed))
        {
            var missingError = $"Privacy Curtain video file was not found: '{trimmed}'.";
            diagnostics?.Invoke($"privacy curtain video fallback to black ({missingError})");
            return new CurtainVideoValidationResult(null, missingError);
        }

        try
        {
            using var stream = new FileStream(
                trimmed,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            if (stream.Length <= 0)
            {
                const string emptyError = "Privacy Curtain video file is empty.";
                diagnostics?.Invoke($"privacy curtain video fallback to black ({emptyError})");
                return new CurtainVideoValidationResult(null, emptyError);
            }

            if (stream.Length > MaxVideoBytes)
            {
                var limitMb = MaxVideoBytes / (1024 * 1024);
                var sizeError = $"Privacy Curtain video exceeds the {limitMb} MB size limit.";
                diagnostics?.Invoke($"privacy curtain video fallback to black ({sizeError})");
                return new CurtainVideoValidationResult(null, sizeError);
            }

            Span<byte> header = stackalloc byte[12];
            var read = stream.Read(header);
            var extension = Path.GetExtension(trimmed);

            if (string.Equals(extension, ".webm", StringComparison.OrdinalIgnoreCase))
            {
                if (read < 4
                    || header[0] != 0x1A
                    || header[1] != 0x45
                    || header[2] != 0xDF
                    || header[3] != 0xA3)
                {
                    const string webmError =
                        "Could not validate Privacy Curtain WebM video header (file may be corrupted or an unsupported container).";
                    diagnostics?.Invoke($"privacy curtain video fallback to black ({webmError})");
                    return new CurtainVideoValidationResult(null, webmError);
                }

                return new CurtainVideoValidationResult(trimmed, null);
            }

            if (read < 8 || !IsMp4TopLevelBox(header.Slice(4, 4)))
            {
                const string mp4Error =
                    "Could not validate Privacy Curtain MP4 video header (file may be corrupted or an unsupported container).";
                diagnostics?.Invoke($"privacy curtain video fallback to black ({mp4Error})");
                return new CurtainVideoValidationResult(null, mp4Error);
            }

            return new CurtainVideoValidationResult(trimmed, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            diagnostics?.Invoke($"privacy curtain video fallback to black ({ex.GetType().Name}: {ex.Message})");
            return new CurtainVideoValidationResult(null, $"Could not read Privacy Curtain video: {ex.Message}");
        }
    }

    private static bool IsMp4TopLevelBox(ReadOnlySpan<byte> fourCc) =>
        (fourCc[0] == (byte)'f' && fourCc[1] == (byte)'t' && fourCc[2] == (byte)'y' && fourCc[3] == (byte)'p')
        || (fourCc[0] == (byte)'m' && fourCc[1] == (byte)'o' && fourCc[2] == (byte)'o' && fourCc[3] == (byte)'v')
        || (fourCc[0] == (byte)'m' && fourCc[1] == (byte)'d' && fourCc[2] == (byte)'a' && fourCc[3] == (byte)'t')
        || (fourCc[0] == (byte)'f' && fourCc[1] == (byte)'r' && fourCc[2] == (byte)'e' && fourCc[3] == (byte)'e')
        || (fourCc[0] == (byte)'w' && fourCc[1] == (byte)'i' && fourCc[2] == (byte)'d' && fourCc[3] == (byte)'e')
        || (fourCc[0] == (byte)'s' && fourCc[1] == (byte)'k' && fourCc[2] == (byte)'i' && fourCc[3] == (byte)'p');

    public static CurtainImageLoadResult TryLoad(string? imagePath, Action<string>? diagnostics = null)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return new CurtainImageLoadResult(null, null);
        }

        var trimmed = imagePath.Trim();
        if (trimmed.IndexOf('\0') >= 0
            || trimmed.StartsWith(@"\\", StringComparison.Ordinal)
            || trimmed.StartsWith("//", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(trimmed))
        {
            const string pathError = "Privacy Curtain image must be a local file path (network paths are not supported).";
            diagnostics?.Invoke($"privacy curtain image fallback to black ({pathError})");
            return new CurtainImageLoadResult(null, pathError);
        }

        if (!IsSupportedExtension(trimmed))
        {
            const string formatError = "Unsupported image format. Choose a PNG, JPG, BMP, or GIF file.";
            diagnostics?.Invoke($"privacy curtain image fallback to black ({formatError})");
            return new CurtainImageLoadResult(null, formatError);
        }

        if (!File.Exists(trimmed))
        {
            var missingError = $"Privacy Curtain image file was not found: '{trimmed}'.";
            diagnostics?.Invoke($"privacy curtain image fallback to black ({missingError})");
            return new CurtainImageLoadResult(null, missingError);
        }

        try
        {
            using var stream = new FileStream(
                trimmed,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            if (stream.CanSeek && stream.Length > MaxImageBytes)
            {
                return CreateTooLargeResult(diagnostics);
            }

            if (!TryReadBoundedBytes(stream, MaxImageBytes, out var bytes))
            {
                return CreateTooLargeResult(diagnostics);
            }

            if (bytes.Length == 0)
            {
                const string emptyError = "Privacy Curtain image file is empty.";
                diagnostics?.Invoke($"privacy curtain image fallback to black ({emptyError})");
                return new CurtainImageLoadResult(null, emptyError);
            }

            using var probeStream = new MemoryStream(bytes, writable: false);
            using var probe = Image.FromStream(probeStream, useEmbeddedColorManagement: false, validateImageData: true);
            if (probe.Width <= 0 || probe.Height <= 0)
            {
                const string emptyDimensionsError = "Privacy Curtain image has invalid dimensions.";
                diagnostics?.Invoke($"privacy curtain image fallback to black ({emptyDimensionsError})");
                return new CurtainImageLoadResult(null, emptyDimensionsError);
            }

            var data = new LoadedCurtainImageData(
                bytes,
                probe.Size,
                ImageAnimator.CanAnimate(probe));
            return new CurtainImageLoadResult(data, null);
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or OutOfMemoryException
            or ExternalException
            or NotSupportedException)
        {
            diagnostics?.Invoke($"privacy curtain image fallback to black ({ex.GetType().Name}: {ex.Message})");
            return new CurtainImageLoadResult(null, $"Could not load Privacy Curtain image: {ex.Message}");
        }
    }

    private static bool TryReadBoundedBytes(Stream stream, int maxBytes, out byte[] bytes)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        var totalRead = 0;

        while (true)
        {
            var remaining = maxBytes - totalRead + 1;
            var toRead = Math.Min(buffer.Length, remaining);
            var read = stream.Read(buffer, 0, toRead);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxBytes)
            {
                bytes = Array.Empty<byte>();
                return false;
            }

            memory.Write(buffer, 0, read);
        }

        bytes = memory.ToArray();
        return true;
    }

    private static CurtainImageLoadResult CreateTooLargeResult(Action<string>? diagnostics)
    {
        var limitMb = MaxImageBytes / (1024 * 1024);
        var error = $"Privacy Curtain image exceeds the {limitMb} MB size limit.";
        diagnostics?.Invoke($"privacy curtain image fallback to black ({error})");
        return new CurtainImageLoadResult(null, error);
    }
}
