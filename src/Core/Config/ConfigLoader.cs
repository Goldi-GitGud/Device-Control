using System.Text;
using System.Text.Json;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

/// <summary>
/// Loads and validates configuration files.
/// <para>
/// Failures never surface exception text: parse problems are reported as a line and
/// column, I/O problems as a stable reason, and every schema problem as a JSON path
/// plus the expected shape. A failed load returns all errors in one result.
/// </para>
/// </summary>
public static class ConfigLoader
{
    private const string DocumentPath = "$";

    private const string InvalidTextMessage = "config contains invalid UTF-16 text";

    private static readonly JsonDocumentOptions DocumentOptions =
        new()
        {
            AllowTrailingCommas = false,
            CommentHandling = JsonCommentHandling.Disallow,
        };

    /// <summary>
    /// Strict UTF-8: a byte sequence that is not valid UTF-8 is a load error instead of
    /// silently becoming U+FFFD. BOM detection stays on, so a UTF-8 BOM or a UTF-16 file
    /// with a BOM is still accepted as it was before.
    /// </summary>
    private static readonly UTF8Encoding StrictUtf8 =
        new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Reads and validates the configuration file at <paramref name="path"/>.</summary>
    public static ConfigLoadResult LoadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Failure(DocumentPath, "config file path is required");
        }

        string text;
        try
        {
            using var reader = new StreamReader(path, StrictUtf8, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            return Failure(DocumentPath, $"config file is not valid UTF-8 text: {path}");
        }
        catch (FileNotFoundException)
        {
            return Failure(DocumentPath, $"config file not found: {path}");
        }
        catch (DirectoryNotFoundException)
        {
            return Failure(DocumentPath, $"config directory not found: {path}");
        }
        catch (UnauthorizedAccessException)
        {
            return Failure(DocumentPath, $"access denied when reading config file: {path}");
        }
        catch (IOException)
        {
            return Failure(DocumentPath, $"config file could not be read: {path}");
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return Failure(DocumentPath, "config file path is not valid");
        }

        return Parse(text);
    }

    /// <summary>Parses and validates configuration text. Used by tests and by the writer.</summary>
    public static ConfigLoadResult Parse(string json)
    {
        if (json is null)
        {
            return Failure(DocumentPath, "configuration text is required");
        }

        // A caller other than LoadFile may hand over the bytes decoded verbatim, so a
        // single leading byte-order mark is not part of the JSON document.
        if (json.Length > 0 && json[0] == '\uFEFF')
        {
            json = json[1..];
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException exception)
        {
            var line = (exception.LineNumber ?? 0) + 1;
            var column = (exception.BytePositionInLine ?? 0) + 1;
            return Failure(DocumentPath, $"invalid JSON at line {line}, column {column}");
        }

        using (document)
        {
            var errors = new List<ConfigError>();
            try
            {
                ConfigValidator.Validate(document.RootElement, errors);
            }
            catch (InvalidOperationException)
            {
                // JsonElement.GetString()/JsonProperty.Name throw when a string contains an
                // unpaired UTF-16 surrogate escape such as "\ud800"; report it, never crash.
                return Failure(DocumentPath, InvalidTextMessage);
            }

            if (errors.Count > 0)
            {
                return ConfigLoadResult.Failure(errors);
            }

            try
            {
                var config = JsonSerializer.Deserialize<ConfigDocument>(json, ConfigJson.Options);
                if (config is null)
                {
                    return Failure(DocumentPath, "configuration must be a JSON object");
                }

                return ConfigLoadResult.Success(ConfigNormalizer.Normalize(config));
            }
            catch (JsonException exception)
            {
                return Failure(NormalizePath(exception.Path), "value could not be read");
            }
            catch (InvalidOperationException)
            {
                return Failure(DocumentPath, InvalidTextMessage);
            }
            catch (NotSupportedException)
            {
                return Failure(DocumentPath, "configuration contains an unsupported value");
            }
        }
    }

    private static string NormalizePath(string? path) =>
        string.IsNullOrEmpty(path) ? DocumentPath : path.StartsWith('$') ? path : "$." + path;

    private static ConfigLoadResult Failure(string path, string message) =>
        ConfigLoadResult.Failure(new[] { new ConfigError(path, message) });
}
