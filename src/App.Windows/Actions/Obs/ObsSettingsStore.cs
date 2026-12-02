using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeviceControl.App.Windows.Actions.Obs;

public sealed record ObsSettingsLoadResult(
    ObsPrivacySettings Settings,
    bool Exists,
    string? Warning = null);

public static class ObsSettingsStore
{
    public const int MaxSettingsFileBytes = 64 * 1024;
    private const int CryptProtectUiForbidden = 0x1;

    private static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("DeviceControl.ObsWebSocket.v1");
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static ObsSettingsLoadResult LoadOrDefault(string settingsPath)
    {
        if (string.IsNullOrWhiteSpace(settingsPath))
        {
            return new ObsSettingsLoadResult(
                ObsPrivacySettings.Default,
                Exists: false,
                Warning: "OBS settings path is empty; using defaults.");
        }

        if (!File.Exists(settingsPath))
        {
            return new ObsSettingsLoadResult(
                ObsPrivacySettings.Default,
                Exists: false);
        }

        try
        {
            var info = new FileInfo(settingsPath);
            if (info.Length > MaxSettingsFileBytes)
            {
                return new ObsSettingsLoadResult(
                    ObsPrivacySettings.Default,
                    Exists: true,
                    Warning: $"OBS settings file exceeds {MaxSettingsFileBytes} bytes; using defaults.");
            }

            var json = File.ReadAllText(settingsPath, Utf8NoBom);
            var parsed = JsonSerializer.Deserialize<ObsPrivacySettings>(json, JsonOptions);
            if (parsed is null)
            {
                return new ObsSettingsLoadResult(
                    ObsPrivacySettings.Default,
                    Exists: true,
                    Warning: "OBS settings file was empty; using defaults.");
            }

            var normalized = parsed with
            {
                Host = ObsPrivacySettings.NormalizeHost(parsed.Host),
                PrivacySceneName = parsed.PrivacySceneName?.Trim() ?? string.Empty,
                ProtectedPasswordBase64 = string.IsNullOrWhiteSpace(parsed.ProtectedPasswordBase64)
                    ? null
                    : parsed.ProtectedPasswordBase64.Trim(),
            };

            if (!normalized.TryValidate(out var validationError))
            {
                return new ObsSettingsLoadResult(
                    ObsPrivacySettings.Default,
                    Exists: true,
                    Warning: validationError);
            }

            return new ObsSettingsLoadResult(normalized, Exists: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return new ObsSettingsLoadResult(
                ObsPrivacySettings.Default,
                Exists: true,
                Warning: $"Failed to read OBS settings: {ex.Message}");
        }
    }

    public static void Save(
        string settingsPath,
        ObsPrivacySettings settings,
        string? newPlaintextPassword = null,
        bool clearPassword = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = settings with
        {
            Host = ObsPrivacySettings.NormalizeHost(settings.Host),
            PrivacySceneName = settings.PrivacySceneName?.Trim() ?? string.Empty,
        };

        if (!normalized.TryValidate(out var error))
        {
            throw new InvalidOperationException(error);
        }

        string? protectedPassword;
        if (clearPassword)
        {
            protectedPassword = null;
        }
        else if (newPlaintextPassword is not null)
        {
            protectedPassword = string.IsNullOrEmpty(newPlaintextPassword)
                ? null
                : ProtectPassword(newPlaintextPassword);
        }
        else
        {
            protectedPassword = string.IsNullOrWhiteSpace(normalized.ProtectedPasswordBase64)
                ? null
                : normalized.ProtectedPasswordBase64.Trim();
        }

        var toPersist = normalized with { ProtectedPasswordBase64 = protectedPassword };
        var fullPath = Path.GetFullPath(settingsPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(toPersist, JsonOptions) + Environment.NewLine;
        var tempPath = Path.Combine(
            directory ?? Path.GetTempPath(),
            Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            File.WriteAllText(tempPath, json, Utf8NoBom);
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
                // Best-effort temp cleanup.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort temp cleanup.
            }
        }
    }

    public static string ProtectPassword(string plaintextPassword)
    {
        ArgumentNullException.ThrowIfNull(plaintextPassword);

        var plainBytes = Encoding.UTF8.GetBytes(plaintextPassword);
        var plainHandle = GCHandle.Alloc(plainBytes, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(DpapiEntropy, GCHandleType.Pinned);
        var outputBlob = default(DataBlob);

        try
        {
            var inputBlob = new DataBlob
            {
                cbData = plainBytes.Length,
                pbData = plainHandle.AddrOfPinnedObject(),
            };
            var entropyBlob = new DataBlob
            {
                cbData = DpapiEntropy.Length,
                pbData = entropyHandle.AddrOfPinnedObject(),
            };

            if (!CryptProtectData(
                    ref inputBlob,
                    IntPtr.Zero,
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out outputBlob))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI CryptProtectData failed.");
            }

            var protectedBytes = new byte[outputBlob.cbData];
            Marshal.Copy(outputBlob.pbData, protectedBytes, 0, outputBlob.cbData);
            return Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
            plainHandle.Free();
            entropyHandle.Free();
            if (outputBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outputBlob.pbData);
            }
        }
    }

    public static bool TryUnprotectPassword(
        string? protectedBase64,
        out string? plaintextPassword,
        out string? errorMessage)
    {
        plaintextPassword = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(protectedBase64))
        {
            return true;
        }

        byte[] protectedBytes;
        try
        {
            protectedBytes = Convert.FromBase64String(protectedBase64.Trim());
        }
        catch (FormatException)
        {
            errorMessage = "Saved OBS password is corrupted (invalid base64). Re-enter the password in Appearance -> OBS Scene.";
            return false;
        }

        var cipherHandle = GCHandle.Alloc(protectedBytes, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(DpapiEntropy, GCHandleType.Pinned);
        var outputBlob = default(DataBlob);
        byte[]? plainBytes = null;

        try
        {
            var inputBlob = new DataBlob
            {
                cbData = protectedBytes.Length,
                pbData = cipherHandle.AddrOfPinnedObject(),
            };
            var entropyBlob = new DataBlob
            {
                cbData = DpapiEntropy.Length,
                pbData = entropyHandle.AddrOfPinnedObject(),
            };

            if (!CryptUnprotectData(
                    ref inputBlob,
                    IntPtr.Zero,
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out outputBlob))
            {
                errorMessage = "Saved OBS password could not be decrypted for this Windows user. Re-enter it in Appearance -> OBS Scene.";
                return false;
            }

            plainBytes = new byte[outputBlob.cbData];
            Marshal.Copy(outputBlob.pbData, plainBytes, 0, outputBlob.cbData);
            plaintextPassword = Encoding.UTF8.GetString(plainBytes);
            return true;
        }
        finally
        {
            if (plainBytes is not null)
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }

            cipherHandle.Free();
            entropyHandle.Free();
            if (outputBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outputBlob.pbData);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        IntPtr szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
