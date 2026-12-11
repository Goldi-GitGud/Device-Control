using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceControl.App.Windows.Ui.Theme;

public sealed record UiThemeLoadResult(
    UiTheme Theme,
    bool LoadedFromFile,
    string? Warning);

public static class UiThemeStore
{
    public const int MaxThemeFileBytes = 256 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static UiThemeLoadResult LoadOrDefault(string themePath)
    {
        if (string.IsNullOrWhiteSpace(themePath))
        {
            return new UiThemeLoadResult(
                UiTheme.SystemDefault,
                LoadedFromFile: false,
                Warning: "Theme path is empty; using System default theme.");
        }

        if (!File.Exists(themePath))
        {
            return new UiThemeLoadResult(
                UiTheme.SystemDefault,
                LoadedFromFile: false,
                Warning: $"Theme file '{themePath}' was not found; using System default theme.");
        }

        string json;
        try
        {
            var fileInfo = new FileInfo(themePath);
            if (fileInfo.Length > MaxThemeFileBytes)
            {
                return CreateOversizedResult(themePath);
            }

            if (!TryReadBoundedText(themePath, out json))
            {
                return CreateOversizedResult(themePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new UiThemeLoadResult(
                UiTheme.SystemDefault,
                LoadedFromFile: false,
                Warning: $"Failed to read theme file '{themePath}': {ex.Message} Using System default theme.");
        }

        UiThemeDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<UiThemeDto>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new UiThemeLoadResult(
                UiTheme.SystemDefault,
                LoadedFromFile: false,
                Warning: $"Theme file '{themePath}' contains invalid JSON ({ex.Message}); using System default theme.");
        }

        if (dto is null)
        {
            return new UiThemeLoadResult(
                UiTheme.SystemDefault,
                LoadedFromFile: false,
                Warning: $"Theme file '{themePath}' is empty; using System default theme.");
        }

        var preset = dto.Preset ?? UiThemePreset.System;
        if (!Enum.IsDefined(preset))
        {
            return new UiThemeLoadResult(
                UiTheme.SystemDefault,
                LoadedFromFile: false,
                Warning: $"Theme file '{themePath}' specifies an unknown preset; using System default theme.");
        }

        if (dto.CurtainImageScaleMode is { } scaleMode && !Enum.IsDefined(scaleMode))
        {
            return new UiThemeLoadResult(
                UiTheme.SystemDefault,
                LoadedFromFile: false,
                Warning: $"Theme file '{themePath}' specifies an unknown curtain image scale mode; using System default theme.");
        }

        if (dto.CurtainMonitorScope is { } monitorScope && !Enum.IsDefined(monitorScope))
        {
            return new UiThemeLoadResult(
                UiTheme.SystemDefault,
                LoadedFromFile: false,
                Warning: $"Theme file '{themePath}' specifies an unknown curtain monitor scope; using System default theme.");
        }

        var baseTheme = UiTheme.ForPreset(preset);
        var merged = baseTheme with
        {
            Preset = preset,
            Background = dto.Background ?? baseTheme.Background,
            Surface = dto.Surface ?? baseTheme.Surface,
            Card = dto.Card ?? baseTheme.Card,
            InputBackground = dto.InputBackground ?? baseTheme.InputBackground,
            Text = dto.Text ?? baseTheme.Text,
            MutedText = dto.MutedText ?? baseTheme.MutedText,
            Accent = dto.Accent ?? baseTheme.Accent,
            AccentText = dto.AccentText ?? baseTheme.AccentText,
            Border = dto.Border ?? baseTheme.Border,
            WarningBackground = dto.WarningBackground ?? baseTheme.WarningBackground,
            WarningText = dto.WarningText ?? baseTheme.WarningText,
            ErrorBackground = dto.ErrorBackground ?? baseTheme.ErrorBackground,
            ErrorText = dto.ErrorText ?? baseTheme.ErrorText,
            FontFamily = dto.FontFamily,
            FontSize = dto.FontSize,
            CurtainImagePath = dto.CurtainImagePath,
            CurtainImageScaleMode = dto.CurtainImageScaleMode ?? baseTheme.CurtainImageScaleMode,
            CurtainMonitorScope = dto.CurtainMonitorScope ?? baseTheme.CurtainMonitorScope,
            ShareMirrorMonitorDeviceName = dto.ShareMirrorMonitorDeviceName,
            CurtainVideoPlayAudio = dto.CurtainVideoPlayAudio ?? baseTheme.CurtainVideoPlayAudio,
            ActionFeedbackSound = dto.ActionFeedbackSound ?? baseTheme.ActionFeedbackSound,
        };

        var errors = UiThemeColors.Validate(merged);
        if (errors.Count > 0)
        {
            return new UiThemeLoadResult(
                UiTheme.SystemDefault,
                LoadedFromFile: false,
                Warning: $"Theme file '{themePath}' has invalid values ({string.Join("; ", errors)}); using System default theme.");
        }

        return new UiThemeLoadResult(
            UiThemeColors.Normalize(merged),
            LoadedFromFile: true,
            Warning: null);
    }

    public static void Save(string themePath, UiTheme theme)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themePath);
        ArgumentNullException.ThrowIfNull(theme);

        var errors = UiThemeColors.Validate(theme);
        if (errors.Count > 0)
        {
            throw new ArgumentException(
                $"Cannot save invalid theme: {string.Join("; ", errors)}",
                nameof(theme));
        }

        var normalized = UiThemeColors.Normalize(theme);
        var fullPath = Path.GetFullPath(themePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(normalized, JsonOptions);
        var tempPath = Path.Combine(
            directory ?? Path.GetTempPath(),
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, Utf8NoBom))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static bool TryReadBoundedText(string themePath, out string json)
    {
        using var stream = new FileStream(themePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.CanSeek && stream.Length > MaxThemeFileBytes)
        {
            json = string.Empty;
            return false;
        }

        var buffer = new byte[MaxThemeFileBytes + 1];
        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            var bytesRead = stream.Read(buffer, totalRead, buffer.Length - totalRead);
            if (bytesRead == 0)
            {
                break;
            }

            totalRead += bytesRead;
        }

        if (totalRead > MaxThemeFileBytes)
        {
            json = string.Empty;
            return false;
        }

        using var memory = new MemoryStream(buffer, 0, totalRead, writable: false);
        using var reader = new StreamReader(memory, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        json = reader.ReadToEnd();
        return true;
    }

    private static UiThemeLoadResult CreateOversizedResult(string themePath) =>
        new(
            UiTheme.SystemDefault,
            LoadedFromFile: false,
            Warning: $"Theme file '{themePath}' exceeds the {MaxThemeFileBytes / 1024} KB ({MaxThemeFileBytes} bytes) size limit; using System default theme.");

    private sealed class UiThemeDto
    {
        public UiThemePreset? Preset { get; set; }
        public string? Background { get; set; }
        public string? Surface { get; set; }
        public string? Card { get; set; }
        public string? InputBackground { get; set; }
        public string? Text { get; set; }
        public string? MutedText { get; set; }
        public string? Accent { get; set; }
        public string? AccentText { get; set; }
        public string? Border { get; set; }
        public string? WarningBackground { get; set; }
        public string? WarningText { get; set; }
        public string? ErrorBackground { get; set; }
        public string? ErrorText { get; set; }
        public string? FontFamily { get; set; }
        public float? FontSize { get; set; }
        public string? CurtainImagePath { get; set; }
        public CurtainImageScaleMode? CurtainImageScaleMode { get; set; }
        public CurtainMonitorScope? CurtainMonitorScope { get; set; }
        public string? ShareMirrorMonitorDeviceName { get; set; }
        public bool? CurtainVideoPlayAudio { get; set; }
        public bool? ActionFeedbackSound { get; set; }
    }
}
