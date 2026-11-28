using System.Text;
using System.Text.Json;
using DeviceControl.Core.Models;

namespace DeviceControl.Core.Config;

/// <summary>
/// Saves configuration atomically and keeps one backup of the previous file.
/// <para>
/// The new document is validated before anything touches disk. It is then written to
/// a temporary file in the destination directory and flushed to disk; only after that
/// is the destination replaced. When a previous file exists, <c>File.Replace</c> moves
/// it to <c>&lt;name&gt;.bak</c> as part of the replacement.
/// </para>
/// </summary>
public static class ConfigWriter
{
    private const string BackupExtension = ".bak";
    private const string DocumentPath = "$";

    /// <summary>
    /// Writes <paramref name="config"/> to <paramref name="path"/>.
    /// Missing parent directories are created. Invalid documents are rejected without
    /// touching an existing file or its backup.
    /// </summary>
    public static ConfigSaveResult Save(string path, ConfigDocument config)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return Failure("config file path is required");
        }

        if (config is null)
        {
            return Failure("configuration is required");
        }

        var normalized = ConfigNormalizer.Normalize(config);

        string json;
        try
        {
            json = JsonSerializer.Serialize(normalized, ConfigJson.Options);
        }
        catch (NotSupportedException)
        {
            return Failure("configuration contains an unsupported value");
        }

        // Round-trip through the loader so save and load can never disagree about
        // what a valid document is.
        var validation = ConfigLoader.Parse(json);
        if (!validation.IsSuccess)
        {
            return ConfigSaveResult.Failure(validation.Errors);
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            return Failure("config file path is not valid");
        }

        var fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrEmpty(fileName))
        {
            return Failure("config file path must name a file");
        }

        var directory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        var backupPath = fullPath + BackupExtension;
        var temporaryPath = Path.Combine(
            directory,
            "." + fileName + "." + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            Directory.CreateDirectory(directory);
            WriteFlushed(temporaryPath, json + "\n");

            if (File.Exists(fullPath))
            {
                try
                {
                    ReplaceWithBackup(temporaryPath, fullPath, backupPath);
                }
                catch (UnauthorizedAccessException)
                {
                    return Failure(
                        $"access denied when writing config file: {fullPath} (backup: {backupPath})");
                }
                catch (IOException)
                {
                    return Failure(
                        $"config file could not be written: {fullPath} (backup: {backupPath})");
                }
            }
            else
            {
                File.Move(temporaryPath, fullPath);
            }

            return ConfigSaveResult.Ok();
        }
        catch (UnauthorizedAccessException)
        {
            return Failure($"access denied when writing config file: {fullPath}");
        }
        catch (DirectoryNotFoundException)
        {
            return Failure($"config directory not found: {fullPath}");
        }
        catch (IOException)
        {
            return Failure($"config file could not be written: {fullPath}");
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return Failure("config file path is not valid");
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    /// <summary>
    /// Replaces <paramref name="fullPath"/> and moves the previous version to
    /// <paramref name="backupPath"/>. A read-only backup — for example one the user marked
    /// read-only after copying it — would otherwise block every future save, so the
    /// attribute is cleared and the replace is retried once.
    /// </summary>
    private static void ReplaceWithBackup(string temporaryPath, string fullPath, string backupPath)
    {
        ClearReadOnly(backupPath);

        try
        {
            File.Replace(temporaryPath, fullPath, backupPath, ignoreMetadataErrors: true);
        }
        catch (Exception exception) when (
            (exception is UnauthorizedAccessException or IOException) && File.Exists(backupPath))
        {
            ClearReadOnly(backupPath);
            File.Replace(temporaryPath, fullPath, backupPath, ignoreMetadataErrors: true);
        }
    }

    private static void ClearReadOnly(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }
        }
        catch (FileNotFoundException)
        {
            // No backup yet: nothing to clear.
        }
        catch (DirectoryNotFoundException)
        {
            // Same as above.
        }
        catch (UnauthorizedAccessException)
        {
            // The replace is what must succeed; its failure names the backup file.
        }
    }

    private static void WriteFlushed(string path, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.WriteThrough);

        stream.Write(bytes, 0, bytes.Length);
        stream.Flush(flushToDisk: true);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: the original file is intact and the temp name is unique.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above.
        }
    }

    private static ConfigSaveResult Failure(string message) =>
        ConfigSaveResult.Failure(new[] { new ConfigError(DocumentPath, message) });
}
