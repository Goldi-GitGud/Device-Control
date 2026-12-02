using System.IO.Compression;
using System.Security;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Logs;

public sealed partial class LocalLogExporter
{
    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly string[] RedactedArguments = ["<redacted>"];

    public LogExportResult ExportToZip(
        ISettingsHostServices services,
        string zipFilePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(zipFilePath);

        var fullZipPath = Path.GetFullPath(zipFilePath);
        var parentDirectory = Path.GetDirectoryName(fullZipPath);
        if (!string.IsNullOrWhiteSpace(parentDirectory))
        {
            Directory.CreateDirectory(parentDirectory);
        }

        var tempZipPath = Path.Combine(
            parentDirectory ?? Path.GetTempPath(),
            Path.GetFileName(fullZipPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");

        var generatedAtUtc = DateTimeOffset.UtcNow;
        var warnings = new List<string>();
        LogExportManifest manifest;

        try
        {
            using (var archiveStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8))
            {
                var appCount = CopyLogs(
                    services.AppLogDirectory,
                    "app-logs",
                    warnings,
                    (fileName, sourceStream) =>
                    {
                        var entry = archive.CreateEntry("app-logs/" + fileName, CompressionLevel.Optimal);
                        using var entryStream = entry.Open();
                        CopyScrubbedLogStream(sourceStream, entryStream, cancellationToken);
                    },
                    cancellationToken);

                var serviceCount = CopyLogs(
                    services.ServiceLogDirectory,
                    "service-logs",
                    warnings,
                    (fileName, sourceStream) =>
                    {
                        var entry = archive.CreateEntry("service-logs/" + fileName, CompressionLevel.Optimal);
                        using var entryStream = entry.Open();
                        CopyScrubbedLogStream(sourceStream, entryStream, cancellationToken);
                    },
                    cancellationToken);

                var sanitizedConfig = BuildSanitizedConfigJson(services.ConfigPath, warnings, out var configIncluded);
                WriteTextEntry(archive, "config-sanitized.json", sanitizedConfig);

                manifest = new LogExportManifest
                {
                    GeneratedAtUtc = generatedAtUtc,
                    AppLogFileCount = appCount,
                    ServiceLogFileCount = serviceCount,
                    ConfigIncluded = configIncluded,
                    Warnings = Array.AsReadOnly(warnings.Select(MaskUserProfilePaths).ToArray()),
                };

                WriteTextEntry(
                    archive,
                    "manifest.json",
                    JsonSerializer.Serialize(manifest, ManifestJsonOptions));
            }

            // Dispose archive and stream before moving so the ZIP central directory is flushed
            // and the temporary file handle is released on Windows.
            File.Move(tempZipPath, fullZipPath, overwrite: true);

            return new LogExportResult
            {
                OutputPath = fullZipPath,
                Manifest = manifest,
            };
        }
        catch
        {
            TryDeleteFile(tempZipPath);
            throw;
        }
    }

    public Task<LogExportResult> ExportToZipAsync(
        ISettingsHostServices services,
        string zipFilePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(zipFilePath);

        return Task.Run(() => ExportToZip(services, zipFilePath, cancellationToken), cancellationToken);
    }

    public LogExportResult ExportToDirectory(
        ISettingsHostServices services,
        string outputDirectoryPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectoryPath);

        var fullOutputDir = Path.GetFullPath(outputDirectoryPath);
        Directory.CreateDirectory(fullOutputDir);

        var generatedAtUtc = DateTimeOffset.UtcNow;
        var warnings = new List<string>();

        var appDir = Path.Combine(fullOutputDir, "app-logs");
        Directory.CreateDirectory(appDir);
        var appCount = CopyLogs(
            services.AppLogDirectory,
            "app-logs",
            warnings,
            (fileName, sourceStream) => CopyScrubbedStreamToFile(sourceStream, Path.Combine(appDir, fileName), cancellationToken),
            cancellationToken);

        var serviceDir = Path.Combine(fullOutputDir, "service-logs");
        Directory.CreateDirectory(serviceDir);
        var serviceCount = CopyLogs(
            services.ServiceLogDirectory,
            "service-logs",
            warnings,
            (fileName, sourceStream) => CopyScrubbedStreamToFile(sourceStream, Path.Combine(serviceDir, fileName), cancellationToken),
            cancellationToken);

        var sanitizedConfig = BuildSanitizedConfigJson(services.ConfigPath, warnings, out var configIncluded);
        File.WriteAllText(Path.Combine(fullOutputDir, "config-sanitized.json"), sanitizedConfig, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var manifest = new LogExportManifest
        {
            GeneratedAtUtc = generatedAtUtc,
            AppLogFileCount = appCount,
            ServiceLogFileCount = serviceCount,
            ConfigIncluded = configIncluded,
            Warnings = Array.AsReadOnly(warnings.Select(MaskUserProfilePaths).ToArray()),
        };

        File.WriteAllText(
            Path.Combine(fullOutputDir, "manifest.json"),
            JsonSerializer.Serialize(manifest, ManifestJsonOptions),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return new LogExportResult
        {
            OutputPath = fullOutputDir,
            Manifest = manifest,
        };
    }

    public static string MaskUserProfilePaths(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var result = value;
        var currentProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(currentProfile))
        {
            result = result.Replace(currentProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);

            var escapedProfile = currentProfile.Replace("\\", "\\\\", StringComparison.Ordinal);
            if (!string.Equals(escapedProfile, currentProfile, StringComparison.Ordinal))
            {
                result = result.Replace(escapedProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
            }
        }

        return WindowsUsersPathRegex().Replace(result, "%USERPROFILE%");
    }

    private static int CopyLogs(
        string? sourceDirectory,
        string label,
        List<string> warnings,
        Action<string, Stream> copyToDestination,
        CancellationToken cancellationToken)
    {
        var files = EnumerateLogFiles(sourceDirectory, label, warnings, cancellationToken);
        var copiedCount = 0;

        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fileName = Path.GetFileName(filePath);
            try
            {
                using var sourceStream = new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                copyToDestination(fileName, sourceStream);
                copiedCount++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (LocalLogReader.IsIoOrAccessFailure(ex))
            {
                warnings.Add($"Failed to export '{fileName}' from {label}: {ex.Message}");
            }
        }

        return copiedCount;
    }

    private static void CopyScrubbedStreamToFile(
        Stream sourceStream,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        using var destinationStream = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None);
        CopyScrubbedLogStream(sourceStream, destinationStream, cancellationToken);
    }

    private static void CopyScrubbedLogStream(
        Stream sourceStream,
        Stream destinationStream,
        CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(
            sourceStream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 4096,
            leaveOpen: true);
        using var writer = new StreamWriter(
            destinationStream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            bufferSize: 4096,
            leaveOpen: true)
        {
            NewLine = "\n",
        };

        while (reader.ReadLine() is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            writer.WriteLine(MaskUserProfilePaths(line));
        }

        writer.Flush();
    }

    private static IReadOnlyList<string> EnumerateLogFiles(
        string? sourceDirectory,
        string label,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
        {
            return Array.Empty<string>();
        }

        try
        {
            return Directory.EnumerateFiles(sourceDirectory)
                .Where(LocalLogReader.IsSupportedLogFile)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (LocalLogReader.IsIoOrAccessFailure(ex))
        {
            warnings.Add($"Could not enumerate {label} directory: {ex.Message}");
            return Array.Empty<string>();
        }
    }

    private static string BuildSanitizedConfigJson(
        string? configPath,
        List<string> warnings,
        out bool configIncluded)
    {
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            warnings.Add("Configuration file was not found; included fallback metadata in config-sanitized.json.");
            configIncluded = false;
            return SerializeFallbackConfig("missing", "Configuration file was not found.");
        }

        string rawText;
        try
        {
            using var stream = new FileStream(
                configPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            rawText = reader.ReadToEnd();
        }
        catch (Exception ex) when (LocalLogReader.IsIoOrAccessFailure(ex))
        {
            warnings.Add($"Could not read configuration file: {ex.Message}");
            configIncluded = false;
            return SerializeFallbackConfig("unreadable", "Configuration file could not be read.");
        }

        var loadResult = ConfigLoader.Parse(rawText);
        if (loadResult.IsSuccess && loadResult.Config is not null)
        {
            var sanitizedDoc = SanitizeConfigDocument(loadResult.Config);
            configIncluded = true;
            return JsonSerializer.Serialize(sanitizedDoc, ConfigJson.Options);
        }

        // Fall back to JSON tree sanitization when schema validation fails so valid JSON
        // still gets Launch arguments redacted and user profile paths masked.
        try
        {
            var node = JsonNode.Parse(rawText);
            if (node is not null)
            {
                var sanitizedNode = SanitizeJsonNode(node);
                warnings.Add("Configuration failed schema validation; exported best-effort sanitized JSON.");
                configIncluded = true;
                return sanitizedNode.ToJsonString(ManifestJsonOptions);
            }
        }
        catch (JsonException)
        {
            // Fall through to safe metadata fallback so raw unparseable secrets are never leaked.
        }

        warnings.Add("Configuration file is unparseable JSON and was omitted from config-sanitized.json.");
        configIncluded = false;
        return SerializeFallbackConfig("unparseable", "Configuration file could not be parsed and was omitted for safety.");
    }

    private static ConfigDocument SanitizeConfigDocument(ConfigDocument document)
    {
        if (document.Actions.Count == 0)
        {
            return document;
        }

        var sanitizedActions = document.Actions
            .Select(action => action with
            {
                Device = action.Device is null ? null : MaskUserProfilePaths(action.Device),
                Executable = action.Executable is null ? null : MaskUserProfilePaths(action.Executable),
                File = action.File is null ? null : MaskUserProfilePaths(action.File),
                Arguments = action.Type == ConfigActionType.Launch && action.Arguments is not null
                    ? RedactedArguments
                    : action.Arguments?.Select(MaskUserProfilePaths).ToArray(),
            })
            .ToArray();

        return document with { Actions = sanitizedActions };
    }

    private static JsonNode SanitizeJsonNode(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                var isLaunchAction = obj.TryGetPropertyValue("type", out var typeNode)
                    && typeNode is JsonValue typeVal
                    && typeVal.TryGetValue<string>(out var typeStr)
                    && string.Equals(typeStr, "launch", StringComparison.OrdinalIgnoreCase);

                foreach (var key in obj.Select(kvp => kvp.Key).ToArray())
                {
                    var child = obj[key];
                    if (child is null)
                    {
                        continue;
                    }

                    if (isLaunchAction && string.Equals(key, "arguments", StringComparison.OrdinalIgnoreCase))
                    {
                        obj[key] = new JsonArray(JsonValue.Create("<redacted>"));
                        continue;
                    }

                    obj[key] = SanitizeJsonNode(child);
                }

                return obj;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var item = array[i];
                    if (item is not null)
                    {
                        array[i] = SanitizeJsonNode(item);
                    }
                }

                return array;

            case JsonValue val when val.TryGetValue<string>(out var text):
                return JsonValue.Create(MaskUserProfilePaths(text))!;

            default:
                return node;
        }
    }

    private static string SerializeFallbackConfig(string status, string message) =>
        JsonSerializer.Serialize(
            new { status, message },
            ManifestJsonOptions);

    private static void WriteTextEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (LocalLogReader.IsIoOrAccessFailure(ex))
        {
            // Best-effort temp cleanup.
        }
    }

    [GeneratedRegex(@"(?i)\b[A-Z]:(?:\\\\|[\\/])Users(?:\\\\|[\\/])[^\\/\r\n""]+")]
    private static partial Regex WindowsUsersPathRegex();
}
