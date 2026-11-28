using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;

namespace DeviceControl.App.Windows.Ui.FirstRun;

/// <summary>
/// Supported elevated service maintenance operations invoked from the settings UI.
/// </summary>
public enum ServiceManagementOperation
{
    /// <summary>Repairs directory ACLs and service registration for the installed service.</summary>
    Repair = 0,

    /// <summary>Stops and removes the service registration without forcing state deletion.</summary>
    Uninstall = 1,
}

/// <summary>
/// Outcome of attempting to start an elevated PowerShell maintenance script.
/// </summary>
public enum ElevatedLaunchResult
{
    /// <summary>The elevated process was started after user UAC consent.</summary>
    Started = 0,

    /// <summary>The user dismissed or cancelled the UAC elevation prompt.</summary>
    CancelledByUser = 1,

    /// <summary>The script or launch parameters failed security validation before execution.</summary>
    Rejected = 2,

    /// <summary>Starting the elevated process failed with an unexpected error.</summary>
    Failed = 3,
}

/// <summary>
/// Validated process start specification for running an admin-owned maintenance script.
/// </summary>
public sealed record ElevatedScriptLaunchSpec
{
    /// <summary>Service management operation represented by this launch spec.</summary>
    public ServiceManagementOperation Operation { get; init; }

    /// <summary>Full path to the Windows PowerShell executable.</summary>
    public string ExecutablePath { get; init; } = string.Empty;

    /// <summary>Validated full path to the staged script.</summary>
    public string ScriptPath { get; init; } = string.Empty;

    /// <summary>Command-line arguments passed to Windows PowerShell.</summary>
    public string Arguments { get; init; } = string.Empty;

    /// <summary>Must be true to allow shell UAC elevation via <see cref="Verb"/>.</summary>
    public bool UseShellExecute { get; init; } = true;

    /// <summary>Shell verb used for UAC elevation (<c>runas</c>).</summary>
    public string Verb { get; init; } = "runas";

    /// <summary>Working directory for the elevated process.</summary>
    public string WorkingDirectory { get; init; } = string.Empty;
}

/// <summary>
/// Verifies that a script and its containing directory are admin-owned and non-writable by standard users.
/// </summary>
public interface IPathSecurityChecker
{
    /// <summary>
    /// Returns true when <paramref name="scriptPath"/> inside <paramref name="trustedScriptsDirectory"/>
    /// exists, is not a reparse point, and denies write/control permissions to non-admin principals.
    /// </summary>
    bool VerifyAdminOwned(string scriptPath, string trustedScriptsDirectory, out string reason);
}

/// <summary>
/// Launches an already-validated elevated script specification via UAC.
/// </summary>
public interface IElevatedProcessLauncher
{
    /// <summary>
    /// Starts the elevated process described by <paramref name="spec"/>.
    /// </summary>
    ElevatedLaunchResult Launch(ElevatedScriptLaunchSpec spec, out string? errorMessage);
}

/// <summary>
/// Windows filesystem attribute and ACL verifier ensuring scripts cannot be modified by standard users.
/// </summary>
public sealed class WindowsPathSecurityChecker : IPathSecurityChecker
{
    private const int GenericWriteMask = 0x40000000;
    private const int GenericAllMask = 0x10000000;

    private const FileSystemRights DisallowedWriteRights =
        FileSystemRights.WriteData |
        FileSystemRights.AppendData |
        FileSystemRights.CreateFiles |
        FileSystemRights.CreateDirectories |
        FileSystemRights.Write |
        FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.ChangePermissions |
        FileSystemRights.TakeOwnership;

    private static readonly HashSet<string> PrivilegedOwnerSids = new(StringComparer.OrdinalIgnoreCase)
    {
        "S-1-5-18",                                                       // NT AUTHORITY\SYSTEM
        "S-1-5-32-544",                                                   // BUILTIN\Administrators
        "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", // NT SERVICE\TrustedInstaller
    };

    private static readonly HashSet<string> RestrictedNonAdminSids = new(StringComparer.OrdinalIgnoreCase)
    {
        "S-1-5-32-545", // BUILTIN\Users
        "S-1-1-0",      // Everyone
        "S-1-5-11",     // NT AUTHORITY\Authenticated Users
        "S-1-5-4",      // NT AUTHORITY\INTERACTIVE
    };

    /// <inheritdoc />
    public bool VerifyAdminOwned(string scriptPath, string trustedScriptsDirectory, out string reason)
    {
        if (string.IsNullOrWhiteSpace(trustedScriptsDirectory))
        {
            reason = "Trusted scripts directory is empty.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(scriptPath))
        {
            reason = "Script path is empty.";
            return false;
        }

        if (!Directory.Exists(trustedScriptsDirectory))
        {
            reason = $"Trusted scripts directory does not exist: '{trustedScriptsDirectory}'.";
            return false;
        }

        if (!File.Exists(scriptPath))
        {
            reason = $"Service script file does not exist: '{scriptPath}'.";
            return false;
        }

        try
        {
            var parentDir = GetParentDirectoryToValidate(trustedScriptsDirectory);

            var dirAttributes = File.GetAttributes(trustedScriptsDirectory);
            if (!VerifyNotReparsePoint(dirAttributes, trustedScriptsDirectory, "Trusted scripts directory", out reason))
            {
                return false;
            }

            var fileAttributes = File.GetAttributes(scriptPath);
            if (!VerifyNotReparsePoint(fileAttributes, scriptPath, "Script file", out reason))
            {
                return false;
            }

            FileAttributes? parentAttributes = null;
            if (parentDir is not null)
            {
                parentAttributes = File.GetAttributes(parentDir.FullName);
                if (!VerifyNotReparsePoint(parentAttributes.Value, parentDir.FullName, "Parent directory", out reason))
                {
                    return false;
                }
            }

            var dirSecurity = new DirectoryInfo(trustedScriptsDirectory)
                .GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            var fileSecurity = new FileInfo(scriptPath)
                .GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            var parentSecurity = parentDir?
                .GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);

            return VerifyPathSecurity(
                scriptPath,
                fileAttributes,
                fileSecurity,
                trustedScriptsDirectory,
                dirAttributes,
                dirSecurity,
                parentDir?.FullName,
                parentAttributes,
                parentSecurity,
                out reason);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PrivilegeNotHeldException)
        {
            reason = $"Failed to inspect security ACLs for '{scriptPath}': {ex.Message}";
            return false;
        }
    }

    internal static bool IsPrivilegedOwnerSid(string sid) =>
        !string.IsNullOrWhiteSpace(sid) && PrivilegedOwnerSids.Contains(sid);

    internal static DirectoryInfo? GetParentDirectoryToValidate(string trustedScriptsDirectory)
    {
        if (string.IsNullOrWhiteSpace(trustedScriptsDirectory))
        {
            return null;
        }

        string fullDir;
        try
        {
            fullDir = Path.GetFullPath(trustedScriptsDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var pathRoot = Path.GetPathRoot(fullDir);
        var trimmed = pathRoot is not null && fullDir.Length > pathRoot.Length
            ? fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : fullDir;

        var parentDir = Directory.GetParent(trimmed);
        return ShouldValidateParentDirectory(parentDir) ? parentDir : null;
    }

    internal static bool ShouldValidateParentDirectory(DirectoryInfo? parentDir)
    {
        if (parentDir is null || parentDir.Parent is null)
        {
            return false;
        }

        var normalizedParent = NormalizeDirectoryPath(parentDir.FullName);
        if (string.IsNullOrEmpty(normalizedParent))
        {
            return false;
        }

        foreach (var programFilesRoot in GetProgramFilesRoots())
        {
            if (string.Equals(normalizedParent, programFilesRoot, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool VerifyPathSecurity(
        string scriptPath,
        FileAttributes scriptAttributes,
        FileSystemSecurity scriptSecurity,
        string trustedScriptsDirectory,
        FileAttributes directoryAttributes,
        FileSystemSecurity directorySecurity,
        string? parentDirectoryPath,
        FileAttributes? parentAttributes,
        FileSystemSecurity? parentSecurity,
        out string reason)
    {
        if (!VerifyNotReparsePoint(directoryAttributes, trustedScriptsDirectory, "Trusted scripts directory", out reason))
        {
            return false;
        }

        if (!VerifyNotReparsePoint(scriptAttributes, scriptPath, "Script file", out reason))
        {
            return false;
        }

        if (parentDirectoryPath is not null &&
            parentAttributes.HasValue &&
            !VerifyNotReparsePoint(parentAttributes.Value, parentDirectoryPath, "Parent directory", out reason))
        {
            return false;
        }

        if (!VerifyEntrySecurity(directorySecurity, trustedScriptsDirectory, "directory", out reason))
        {
            return false;
        }

        if (!VerifyEntrySecurity(scriptSecurity, scriptPath, "script file", out reason))
        {
            return false;
        }

        if (parentDirectoryPath is not null &&
            parentSecurity is not null &&
            !VerifyEntrySecurity(parentSecurity, parentDirectoryPath, "parent directory", out reason))
        {
            return false;
        }

        reason = string.Empty;
        return true;
    }

    internal static bool VerifyNotReparsePoint(
        FileAttributes attributes,
        string path,
        string label,
        out string reason)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            reason = $"{label} is a reparse point and cannot be trusted: '{path}'.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    internal static bool VerifyEntrySecurity(
        FileSystemSecurity security,
        string path,
        string kind,
        out string reason)
    {
        ArgumentNullException.ThrowIfNull(security);

        var ownerSid = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (ownerSid is null || !IsPrivilegedOwnerSid(ownerSid.Value))
        {
            reason =
                $"Owner of {kind} '{path}' ('{ownerSid?.Value ?? "unknown"}') is not a privileged administrator or system account.";
            return false;
        }

        return VerifyAccessRules(security, path, kind, out reason);
    }

    private static IReadOnlyList<string> GetProgramFilesRoots()
    {
        var candidates = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetEnvironmentVariable("ProgramFiles"),
            Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
            Environment.GetEnvironmentVariable("ProgramW6432"),
        };

        var roots = new List<string>(candidates.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            var normalized = NormalizeDirectoryPath(candidate);
            if (!string.IsNullOrEmpty(normalized) && seen.Add(normalized))
            {
                roots.Add(normalized);
            }
        }

        return roots;
    }

    private static string NormalizeDirectoryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            var full = Path.GetFullPath(path);
            var root = Path.GetPathRoot(full);
            return root is not null && full.Length > root.Length
                ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }
    }

    private static bool VerifyAccessRules(
        FileSystemSecurity security,
        string path,
        string kind,
        out string reason)
    {
        var rules = security.GetAccessRules(
            includeExplicit: true,
            includeInherited: true,
            targetType: typeof(SecurityIdentifier));

        foreach (FileSystemAccessRule rule in rules)
        {
            if (rule.AccessControlType != AccessControlType.Allow)
            {
                continue;
            }

            if (rule.IdentityReference is not SecurityIdentifier sid ||
                !RestrictedNonAdminSids.Contains(sid.Value))
            {
                continue;
            }

            var rawRights = (int)rule.FileSystemRights;
            var disallowedMask = (int)DisallowedWriteRights | GenericWriteMask | GenericAllMask;
            if ((rawRights & disallowedMask) != 0)
            {
                reason =
                    $"Permissive Allow ACL on {kind} '{path}' grants write or control rights ({rule.FileSystemRights}) to '{sid.Value}'.";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }
}

/// <summary>
/// Validates staged service script paths and builds allowlisted UAC launch specifications.
/// </summary>
public sealed class ServiceScriptValidator
{
    /// <summary>Filename of the allowlisted service repair/install script.</summary>
    public const string InstallScriptFileName = "install-service.ps1";

    /// <summary>Filename of the allowlisted service uninstall script.</summary>
    public const string UninstallScriptFileName = "uninstall-service.ps1";

    private readonly IPathSecurityChecker securityChecker;
    private readonly string trustedScriptsDirectory;

    /// <summary>
    /// Initializes a validator using <paramref name="securityChecker"/> and <paramref name="trustedScriptsDirectory"/>.
    /// </summary>
    public ServiceScriptValidator(
        IPathSecurityChecker? securityChecker = null,
        string? trustedScriptsDirectory = null)
    {
        this.securityChecker = securityChecker ?? new WindowsPathSecurityChecker();
        this.trustedScriptsDirectory = string.IsNullOrWhiteSpace(trustedScriptsDirectory)
            ? DefaultTrustedScriptsDirectory
            : trustedScriptsDirectory;
    }

    /// <summary>
    /// Default admin-owned scripts directory under Program Files (<c>%ProgramFiles%\DeviceControl\install</c>).
    /// </summary>
    public static string DefaultTrustedScriptsDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "DeviceControl",
            "install");

    /// <summary>
    /// Full path to the 64-bit Windows PowerShell executable under System32.
    /// </summary>
    public static string PowerShellExecutablePath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32",
            "WindowsPowerShell",
            "v1.0",
            "powershell.exe");

    /// <summary>Configured trusted directory expected to hold staged scripts.</summary>
    public string TrustedScriptsDirectory => trustedScriptsDirectory;

    /// <summary>
    /// Builds and validates a launch specification for <paramref name="operation"/> inside
    /// <see cref="TrustedScriptsDirectory"/>.
    /// </summary>
    public bool TryBuildSpec(
        ServiceManagementOperation operation,
        out ElevatedScriptLaunchSpec? spec,
        out string reason)
    {
        spec = null;
        if (!TryValidateDirectoryPath(trustedScriptsDirectory, "Trusted scripts directory", out var normalizedDir, out reason))
        {
            return false;
        }

        var expectedFileName = GetExpectedFileName(operation);
        if (expectedFileName is null)
        {
            reason = $"Unsupported service management operation: {operation}.";
            return false;
        }

        var candidatePath = Path.Combine(normalizedDir, expectedFileName);
        return TryValidateAndBuildSpec(operation, candidatePath, out spec, out reason);
    }

    /// <summary>
    /// Validates <paramref name="scriptPath"/> against allowlist, traversal, user-writable root,
    /// and admin-owned ACL rules before building an <see cref="ElevatedScriptLaunchSpec"/>.
    /// </summary>
    public bool TryValidateAndBuildSpec(
        ServiceManagementOperation operation,
        string scriptPath,
        out ElevatedScriptLaunchSpec? spec,
        out string reason)
    {
        spec = null;

        var expectedFileName = GetExpectedFileName(operation);
        if (expectedFileName is null)
        {
            reason = $"Unsupported service management operation: {operation}.";
            return false;
        }

        if (!TryValidateDirectoryPath(trustedScriptsDirectory, "Trusted scripts directory", out var normalizedTrustedDir, out reason))
        {
            return false;
        }

        if (!TryValidateFilePath(scriptPath, out var normalizedScriptPath, out reason))
        {
            return false;
        }

        var actualFileName = Path.GetFileName(normalizedScriptPath);
        if (!string.Equals(actualFileName, expectedFileName, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"Script '{actualFileName}' is not allowlisted for {operation}; expected '{expectedFileName}'.";
            return false;
        }

        var scriptDirectory = Path.GetDirectoryName(normalizedScriptPath)?.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);

        if (!string.Equals(scriptDirectory, normalizedTrustedDir, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"Script path '{normalizedScriptPath}' is outside trusted directory '{normalizedTrustedDir}'.";
            return false;
        }

        if (IsUnderUserWritableRoot(normalizedScriptPath, out var matchedRoot))
        {
            reason = $"Script path '{normalizedScriptPath}' resides under user-writable root '{matchedRoot}' and cannot be launched elevated.";
            return false;
        }

        if (!securityChecker.VerifyAdminOwned(normalizedScriptPath, normalizedTrustedDir, out reason))
        {
            return false;
        }

        var arguments = BuildArguments(operation, normalizedScriptPath);
        spec = new ElevatedScriptLaunchSpec
        {
            Operation = operation,
            ExecutablePath = PowerShellExecutablePath,
            ScriptPath = normalizedScriptPath,
            Arguments = arguments,
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = normalizedTrustedDir,
        };

        reason = string.Empty;
        return true;
    }

    private static string? GetExpectedFileName(ServiceManagementOperation operation) =>
        operation switch
        {
            ServiceManagementOperation.Repair => InstallScriptFileName,
            ServiceManagementOperation.Uninstall => UninstallScriptFileName,
            _ => null,
        };

    private static string BuildArguments(ServiceManagementOperation operation, string scriptPath) =>
        operation switch
        {
            ServiceManagementOperation.Repair =>
                $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" -RepairInstalled",
            ServiceManagementOperation.Uninstall =>
                $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\"",
            _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
        };

    private static bool TryValidateDirectoryPath(
        string path,
        string label,
        out string normalized,
        out string reason)
    {
        normalized = string.Empty;
        if (!TryValidateCommonPathRules(path, label, out var fullPath, out reason))
        {
            return false;
        }

        normalized = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (IsUnderUserWritableRoot(normalized, out var matchedRoot))
        {
            reason = $"{label} '{normalized}' resides under user-writable root '{matchedRoot}'.";
            return false;
        }

        return true;
    }

    private static bool TryValidateFilePath(
        string path,
        out string normalized,
        out string reason) =>
        TryValidateCommonPathRules(path, "Script path", out normalized, out reason);

    private static bool TryValidateCommonPathRules(
        string path,
        string label,
        out string normalized,
        out string reason)
    {
        normalized = string.Empty;

        if (string.IsNullOrWhiteSpace(path))
        {
            reason = $"{label} cannot be empty.";
            return false;
        }

        if (IsUncOrDevicePath(path))
        {
            reason = $"{label} '{path}' uses a UNC or device path, which is not allowed.";
            return false;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            reason = $"{label} '{path}' must be a fully qualified local path.";
            return false;
        }

        if (ContainsTraversalSegment(path))
        {
            reason = $"{label} '{path}' contains '..' path traversal segments, which are not allowed.";
            return false;
        }

        try
        {
            normalized = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            reason = $"{label} '{path}' is invalid: {ex.Message}";
            return false;
        }

        if (IsUncOrDevicePath(normalized))
        {
            reason = $"{label} '{normalized}' resolves to a UNC or device path, which is not allowed.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static bool IsUncOrDevicePath(string path)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.StartsWith("//", StringComparison.Ordinal))
        {
            return true;
        }

        return Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsUnc;
    }

    private static bool ContainsTraversalSegment(string path)
    {
        var segments = path.Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            if (string.Equals(segment, "..", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUnderUserWritableRoot(string fullPath, out string matchedRoot)
    {
        foreach (var root in GetUserWritableRoots())
        {
            if (string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase) ||
                fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                matchedRoot = root;
                return true;
            }
        }

        matchedRoot = string.Empty;
        return false;
    }

    private static IReadOnlyList<string> GetUserWritableRoots()
    {
        var candidates = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("USERPROFILE"),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetEnvironmentVariable("LOCALAPPDATA"),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetEnvironmentVariable("APPDATA"),
            Path.GetTempPath(),
            Environment.GetEnvironmentVariable("TEMP"),
            Environment.GetEnvironmentVariable("TMP"),
            Environment.GetEnvironmentVariable("PUBLIC"),
        };

        var roots = new List<string>(candidates.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            try
            {
                var normalized = Path.GetFullPath(candidate).TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar);

                if (!string.IsNullOrEmpty(normalized) && seen.Add(normalized))
                {
                    roots.Add(normalized);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Ignore malformed environment overrides.
            }
        }

        return roots;
    }
}

/// <summary>
/// Launches validated service scripts using Windows shell UAC elevation (<c>runas</c>).
/// </summary>
public sealed class WindowsElevatedProcessLauncher : IElevatedProcessLauncher
{
    private const int ErrorCancelled = 1223;

    private readonly ServiceScriptValidator validator;

    /// <summary>
    /// Initializes the launcher using <paramref name="validator"/> to verify specs before execution.
    /// </summary>
    public WindowsElevatedProcessLauncher(ServiceScriptValidator? validator = null)
    {
        this.validator = validator ?? new ServiceScriptValidator();
    }

    /// <inheritdoc />
    public ElevatedLaunchResult Launch(ElevatedScriptLaunchSpec spec, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(spec);

        if (!spec.UseShellExecute ||
            !string.Equals(spec.Verb, "runas", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "Elevated launch requires UseShellExecute=true and Verb='runas'.";
            return ElevatedLaunchResult.Rejected;
        }

        if (!validator.TryValidateAndBuildSpec(spec.Operation, spec.ScriptPath, out var validatedSpec, out var reason) ||
            validatedSpec is null)
        {
            errorMessage = reason;
            return ElevatedLaunchResult.Rejected;
        }

        if (!string.Equals(spec.ExecutablePath, validatedSpec.ExecutablePath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(spec.Arguments, validatedSpec.Arguments, StringComparison.Ordinal))
        {
            errorMessage = "Launch specification does not match the allowlisted PowerShell executable or arguments.";
            return ElevatedLaunchResult.Rejected;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = validatedSpec.ExecutablePath,
            Arguments = validatedSpec.Arguments,
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = validatedSpec.WorkingDirectory,
        };

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                errorMessage = "Elevated PowerShell process did not start.";
                return ElevatedLaunchResult.Failed;
            }

            errorMessage = null;
            return ElevatedLaunchResult.Started;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            errorMessage = "Administrator elevation was cancelled by the user.";
            return ElevatedLaunchResult.CancelledByUser;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            errorMessage = ex.Message;
            return ElevatedLaunchResult.Failed;
        }
    }
}
