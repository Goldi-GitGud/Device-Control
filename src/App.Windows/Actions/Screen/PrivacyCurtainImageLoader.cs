using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Ui.Theme;

namespace DeviceControl.App.Windows.Actions.Screen;

public sealed record PrivacyCurtainVisualOptions(
    string? ImagePath,
    CurtainImageScaleMode ScaleMode,
    CurtainMonitorScope MonitorScope = CurtainMonitorScope.AllMonitors)
{
    public static PrivacyCurtainVisualOptions DefaultBlack { get; } =
        new(null, CurtainImageScaleMode.Fit, CurtainMonitorScope.AllMonitors);

    public static PrivacyCurtainVisualOptions LoadFromThemePath(string themePath)
    {
        try
        {
            var result = UiThemeStore.LoadOrDefault(themePath);
            return new PrivacyCurtainVisualOptions(
                result.Theme.CurtainImagePath,
                result.Theme.CurtainImageScaleMode,
                result.Theme.CurtainMonitorScope);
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

public static class PrivacyCurtainImageLoader
{
    public const int MaxImageBytes = 25 * 1024 * 1024;

    private static readonly HashSet<string> SupportedExtensionSet = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",
        ".jpg",
        ".jpeg",
        ".bmp",
        ".gif",
    };

    public static IReadOnlyCollection<string> SupportedExtensions => SupportedExtensionSet;

    public static bool IsSupportedExtension(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var extension = Path.GetExtension(path.Trim());
        return SupportedExtensionSet.Contains(extension);
    }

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
