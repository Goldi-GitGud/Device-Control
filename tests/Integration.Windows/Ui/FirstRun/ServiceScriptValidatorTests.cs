using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using DeviceControl.App.Windows.Ui.FirstRun;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.FirstRun;

public sealed class ServiceScriptValidatorTests
{
    private const string DefaultTrustedDir = @"C:\Program Files\DeviceControl\install";

    [Fact]
    public void TryValidateAndBuildSpec_AcceptsValidAdminOwnedRepairAndUninstallPathsWithExactArgs()
    {
        var checker = new StubPathSecurityChecker(isValid: true);
        var validator = new ServiceScriptValidator(checker, DefaultTrustedDir);

        var repairPath = Path.Combine(DefaultTrustedDir, "install-service.ps1");
        var repairOk = validator.TryValidateAndBuildSpec(
            ServiceManagementOperation.Repair,
            repairPath,
            out var repairSpec,
            out var repairReason);

        Assert.True(repairOk, repairReason);
        Assert.NotNull(repairSpec);
        Assert.Equal(ServiceManagementOperation.Repair, repairSpec!.Operation);
        Assert.Equal(ServiceScriptValidator.PowerShellExecutablePath, repairSpec.ExecutablePath);
        Assert.Equal(repairPath, repairSpec.ScriptPath);
        Assert.Equal(
            $"-NoProfile -ExecutionPolicy Bypass -File \"{repairPath}\" -RepairInstalled",
            repairSpec.Arguments);
        Assert.True(repairSpec.UseShellExecute);
        Assert.Equal("runas", repairSpec.Verb);
        Assert.Equal(DefaultTrustedDir, repairSpec.WorkingDirectory);

        var uninstallPath = Path.Combine(DefaultTrustedDir, "uninstall-service.ps1");
        var uninstallOk = validator.TryValidateAndBuildSpec(
            ServiceManagementOperation.Uninstall,
            uninstallPath,
            out var uninstallSpec,
            out var uninstallReason);

        Assert.True(uninstallOk, uninstallReason);
        Assert.NotNull(uninstallSpec);
        Assert.Equal(ServiceManagementOperation.Uninstall, uninstallSpec!.Operation);
        Assert.Equal(ServiceScriptValidator.PowerShellExecutablePath, uninstallSpec.ExecutablePath);
        Assert.Equal(uninstallPath, uninstallSpec.ScriptPath);
        Assert.Equal(
            $"-NoProfile -ExecutionPolicy Bypass -File \"{uninstallPath}\"",
            uninstallSpec.Arguments);
        Assert.DoesNotContain("-Force", uninstallSpec.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("-RemoveData", uninstallSpec.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.True(uninstallSpec.UseShellExecute);
        Assert.Equal("runas", uninstallSpec.Verb);
    }

    [Fact]
    public void TryValidateAndBuildSpec_RejectsUserWritableRootsAndRepoPaths()
    {
        var checker = new StubPathSecurityChecker(isValid: true);
        var validator = new ServiceScriptValidator(checker, DefaultTrustedDir);

        var candidates = new[]
        {
            Path.Combine(Path.GetTempPath(), "install-service.ps1"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeviceControl", "install-service.ps1"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeviceControl", "install-service.ps1"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "repo", "tools", "install", "install-service.ps1"),
            Path.Combine(AppContext.BaseDirectory, "tools", "install", "install-service.ps1"),
        };

        var publicRoot = Environment.GetEnvironmentVariable("PUBLIC");
        if (!string.IsNullOrWhiteSpace(publicRoot))
        {
            candidates = [.. candidates, Path.Combine(publicRoot, "install-service.ps1")];
        }

        foreach (var path in candidates)
        {
            var ok = validator.TryValidateAndBuildSpec(
                ServiceManagementOperation.Repair,
                path,
                out var spec,
                out var reason);

            Assert.False(ok, $"Expected rejection for '{path}'.");
            Assert.Null(spec);
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }

        Assert.Equal(0, checker.CallCount);
    }

    [Fact]
    public void TryBuildSpec_RejectsUserWritableTrustedDirectory()
    {
        using var tempDir = new TempUiDirectory("validator-trusted-temp");
        File.WriteAllText(tempDir.PathFor("install-service.ps1"), "# dummy");

        var checker = new StubPathSecurityChecker(isValid: true);
        var validator = new ServiceScriptValidator(checker, tempDir.Root);

        var ok = validator.TryBuildSpec(ServiceManagementOperation.Repair, out var spec, out var reason);

        Assert.False(ok);
        Assert.Null(spec);
        Assert.Contains("user-writable", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, checker.CallCount);
    }

    [Theory]
    [InlineData(@"tools\install\install-service.ps1")]
    [InlineData(@"install-service.ps1")]
    [InlineData(@"\\server\share\DeviceControl\install\install-service.ps1")]
    [InlineData(@"\\?\C:\Program Files\DeviceControl\install\install-service.ps1")]
    [InlineData(@"C:\Program Files\DeviceControl\install\..\install\install-service.ps1")]
    [InlineData(@"C:\Program Files\DeviceControl\install\evil.ps1")]
    [InlineData(@"C:\Program Files\DeviceControl\install\uninstall-service.ps1")]
    [InlineData(@"C:\Program Files\OtherFolder\install-service.ps1")]
    [InlineData(@"C:\Program Files\DeviceControl\install\sub\install-service.ps1")]
    public void TryValidateAndBuildSpec_RejectsTraversalUncRelativeWrongFilenameAndOutsideTrustedDir(string candidate)
    {
        var checker = new StubPathSecurityChecker(isValid: true);
        var validator = new ServiceScriptValidator(checker, DefaultTrustedDir);

        var ok = validator.TryValidateAndBuildSpec(
            ServiceManagementOperation.Repair,
            candidate,
            out var spec,
            out var reason);

        Assert.False(ok);
        Assert.Null(spec);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(0, checker.CallCount);
    }

    [Fact]
    public void TryValidateAndBuildSpec_RejectsMissingFilesWithDefaultWindowsPathSecurityChecker()
    {
        var validator = new ServiceScriptValidator(
            new WindowsPathSecurityChecker(),
            @"C:\Program Files\DeviceControl\NonExistentInstallDir-" + Guid.NewGuid().ToString("N"));

        var ok = validator.TryBuildSpec(ServiceManagementOperation.Repair, out var spec, out var reason);

        Assert.False(ok);
        Assert.Null(spec);
        Assert.Contains("does not exist", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WindowsPathSecurityChecker_RejectsReparsePointDirectory()
    {
        using var tempDir = new TempUiDirectory("reparse-dir");
        var realTarget = tempDir.PathFor("target");
        var junctionDir = tempDir.PathFor("junction");
        Directory.CreateDirectory(realTarget);
        File.WriteAllText(Path.Combine(realTarget, "install-service.ps1"), "# dummy");

        var created = CreateDirectoryJunction(junctionDir, realTarget);
        Assert.True(created, "Failed to create NTFS directory junction for reparse point test.");

        var checker = new WindowsPathSecurityChecker();
        var ok = checker.VerifyAdminOwned(
            Path.Combine(junctionDir, "install-service.ps1"),
            junctionDir,
            out var reason);

        Assert.False(ok);
        Assert.Contains("reparse point", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("S-1-5-18", true)]                                                       // NT AUTHORITY\SYSTEM
    [InlineData("S-1-5-32-544", true)]                                                   // BUILTIN\Administrators
    [InlineData("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", true)] // NT SERVICE\TrustedInstaller
    [InlineData("S-1-5-21-100-200-300-1001", false)]                                     // Standard user SID
    [InlineData("S-1-1-0", false)]                                                       // Everyone
    [InlineData("S-1-5-32-545", false)]                                                  // BUILTIN\Users
    [InlineData("", false)]
    public void IsPrivilegedOwnerSid_AllowsOnlySystemAdministratorsAndTrustedInstaller(string sid, bool expected)
    {
        Assert.Equal(expected, WindowsPathSecurityChecker.IsPrivilegedOwnerSid(sid));
    }

    [Fact]
    public void WindowsPathSecurityChecker_RejectsPermissiveAclsAndAllowsReadExecuteOnlyForUsers()
    {
        using var tempDir = new TempUiDirectory("acl-check");
        var scriptDir = tempDir.PathFor("install");
        Directory.CreateDirectory(scriptDir);
        var scriptPath = Path.Combine(scriptDir, "install-service.ps1");
        File.WriteAllText(scriptPath, "# dummy");

        var currentUser = WindowsIdentity.GetCurrent().User!;
        var usersSid = new SecurityIdentifier("S-1-5-32-545"); // BUILTIN\Users
        var everyoneSid = new SecurityIdentifier("S-1-1-0");   // Everyone
        var adminSid = new SecurityIdentifier("S-1-5-32-544"); // BUILTIN\Administrators
        var systemSid = new SecurityIdentifier("S-1-5-18");    // NT AUTHORITY\SYSTEM

        // 1. On disk in %TEMP%, even with strict ACEs, non-privileged owner must be rejected.
        ApplyStrictAcl(scriptDir, scriptPath, currentUser, usersSid, FileSystemRights.ReadAndExecute);

        var checker = new WindowsPathSecurityChecker();
        var onDiskOk = checker.VerifyAdminOwned(scriptPath, scriptDir, out var onDiskReason);
        if (!WindowsPathSecurityChecker.IsPrivilegedOwnerSid(currentUser.Value))
        {
            Assert.False(onDiskOk);
            Assert.Contains("owner", onDiskReason, StringComparison.OrdinalIgnoreCase);
        }

        // 2. With privileged owner (Administrators / SYSTEM), strict ReadAndExecute for Users passes.
        var parentSecurity = CreateStrictDirectorySecurity(systemSid, usersSid, FileSystemRights.ReadAndExecute);
        var dirSecurity = CreateStrictDirectorySecurity(adminSid, usersSid, FileSystemRights.ReadAndExecute);
        var fileSecurity = CreateStrictFileSecurity(adminSid, usersSid, FileSystemRights.ReadAndExecute);

        var cleanOk = WindowsPathSecurityChecker.VerifyPathSecurity(
            scriptPath,
            FileAttributes.Normal,
            fileSecurity,
            scriptDir,
            FileAttributes.Directory,
            dirSecurity,
            tempDir.Root,
            FileAttributes.Directory,
            parentSecurity,
            out var cleanReason);
        Assert.True(cleanOk, cleanReason);

        // 3. Grant BUILTIN\Users WriteData on script -> must reject.
        var permissiveFileSecurity = CreateStrictFileSecurity(adminSid, usersSid, FileSystemRights.ReadAndExecute);
        permissiveFileSecurity.AddAccessRule(new FileSystemAccessRule(
            usersSid,
            FileSystemRights.WriteData,
            AccessControlType.Allow));

        var writeOk = WindowsPathSecurityChecker.VerifyPathSecurity(
            scriptPath,
            FileAttributes.Normal,
            permissiveFileSecurity,
            scriptDir,
            FileAttributes.Directory,
            dirSecurity,
            tempDir.Root,
            FileAttributes.Directory,
            parentSecurity,
            out var writeReason);
        Assert.False(writeOk);
        Assert.Contains("S-1-5-32-545", writeReason, StringComparison.OrdinalIgnoreCase);

        // 4. Grant Everyone Modify on directory -> must reject.
        var permissiveDirSecurity = CreateStrictDirectorySecurity(adminSid, usersSid, FileSystemRights.ReadAndExecute);
        permissiveDirSecurity.AddAccessRule(new FileSystemAccessRule(
            everyoneSid,
            FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));

        var dirModifyOk = WindowsPathSecurityChecker.VerifyPathSecurity(
            scriptPath,
            FileAttributes.Normal,
            fileSecurity,
            scriptDir,
            FileAttributes.Directory,
            permissiveDirSecurity,
            tempDir.Root,
            FileAttributes.Directory,
            parentSecurity,
            out var dirModifyReason);
        Assert.False(dirModifyOk);
        Assert.Contains("S-1-1-0", dirModifyReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WindowsPathSecurityChecker_RejectsNonPrivilegedOwnersAndParentDirectoryAclOrReparseIssues()
    {
        const string parentPath = @"C:\Program Files\DeviceControl";
        const string scriptDir = @"C:\Program Files\DeviceControl\install";
        const string scriptPath = @"C:\Program Files\DeviceControl\install\install-service.ps1";

        var adminSid = new SecurityIdentifier("S-1-5-32-544");
        var trustedInstallerSid = new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        var nonAdminUserSid = new SecurityIdentifier("S-1-5-21-100-200-300-1001");
        var usersSid = new SecurityIdentifier("S-1-5-32-545");

        var validParent = CreateStrictDirectorySecurity(trustedInstallerSid, usersSid, FileSystemRights.ReadAndExecute);
        var validDir = CreateStrictDirectorySecurity(adminSid, usersSid, FileSystemRights.ReadAndExecute);
        var validFile = CreateStrictFileSecurity(adminSid, usersSid, FileSystemRights.ReadAndExecute);

        // TrustedInstaller owner on parent + Administrators on dir/file is accepted.
        Assert.True(WindowsPathSecurityChecker.VerifyPathSecurity(
            scriptPath,
            FileAttributes.Normal,
            validFile,
            scriptDir,
            FileAttributes.Directory,
            validDir,
            parentPath,
            FileAttributes.Directory,
            validParent,
            out var validReason), validReason);

        // Non-privileged owner on script file is rejected.
        var userOwnedFile = CreateStrictFileSecurity(nonAdminUserSid, usersSid, FileSystemRights.ReadAndExecute);
        Assert.False(WindowsPathSecurityChecker.VerifyPathSecurity(
            scriptPath,
            FileAttributes.Normal,
            userOwnedFile,
            scriptDir,
            FileAttributes.Directory,
            validDir,
            parentPath,
            FileAttributes.Directory,
            validParent,
            out var fileOwnerReason));
        Assert.Contains("owner", fileOwnerReason, StringComparison.OrdinalIgnoreCase);

        // Non-privileged owner on parent directory is rejected.
        var userOwnedParent = CreateStrictDirectorySecurity(nonAdminUserSid, usersSid, FileSystemRights.ReadAndExecute);
        Assert.False(WindowsPathSecurityChecker.VerifyPathSecurity(
            scriptPath,
            FileAttributes.Normal,
            validFile,
            scriptDir,
            FileAttributes.Directory,
            validDir,
            parentPath,
            FileAttributes.Directory,
            userOwnedParent,
            out var parentOwnerReason));
        Assert.Contains("parent directory", parentOwnerReason, StringComparison.OrdinalIgnoreCase);

        // Permissive Allow ACL on parent directory is rejected.
        var writableParent = CreateStrictDirectorySecurity(adminSid, usersSid, FileSystemRights.ReadAndExecute);
        writableParent.AddAccessRule(new FileSystemAccessRule(
            usersSid,
            FileSystemRights.CreateFiles,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        Assert.False(WindowsPathSecurityChecker.VerifyPathSecurity(
            scriptPath,
            FileAttributes.Normal,
            validFile,
            scriptDir,
            FileAttributes.Directory,
            validDir,
            parentPath,
            FileAttributes.Directory,
            writableParent,
            out var parentAclReason));
        Assert.Contains("parent directory", parentAclReason, StringComparison.OrdinalIgnoreCase);

        // Reparse point on parent directory is rejected.
        Assert.False(WindowsPathSecurityChecker.VerifyPathSecurity(
            scriptPath,
            FileAttributes.Normal,
            validFile,
            scriptDir,
            FileAttributes.Directory,
            validDir,
            parentPath,
            FileAttributes.Directory | FileAttributes.ReparsePoint,
            validParent,
            out var parentReparseReason));
        Assert.Contains("reparse point", parentReparseReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WindowsPathSecurityChecker_RejectsParentReparsePointOnDiskAndSkipsProgramFilesAndDriveRootParents()
    {
        using var tempDir = new TempUiDirectory("parent-reparse");
        var realParent = tempDir.PathFor("real-parent");
        var realInstall = Path.Combine(realParent, "install");
        Directory.CreateDirectory(realInstall);
        File.WriteAllText(Path.Combine(realInstall, "install-service.ps1"), "# dummy");

        var junctionParent = tempDir.PathFor("junction-parent");
        var created = CreateDirectoryJunction(junctionParent, realParent);
        Assert.True(created, "Failed to create NTFS directory junction for parent reparse point test.");

        var checker = new WindowsPathSecurityChecker();
        var junctionInstall = Path.Combine(junctionParent, "install");
        var ok = checker.VerifyAdminOwned(
            Path.Combine(junctionInstall, "install-service.ps1"),
            junctionInstall,
            out var reason);

        Assert.False(ok);
        Assert.Contains("reparse point", reason, StringComparison.OrdinalIgnoreCase);

        // Parent selection rules: validates %ProgramFiles%\DeviceControl, skips %ProgramFiles% and drive roots.
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            var defaultParent = WindowsPathSecurityChecker.GetParentDirectoryToValidate(
                Path.Combine(programFiles, "DeviceControl", "install"));
            Assert.NotNull(defaultParent);
            Assert.Equal("DeviceControl", defaultParent!.Name, StringComparer.OrdinalIgnoreCase);

            Assert.Null(WindowsPathSecurityChecker.GetParentDirectoryToValidate(
                Path.Combine(programFiles, "install")));
        }

        Assert.Null(WindowsPathSecurityChecker.GetParentDirectoryToValidate(@"C:\install"));
    }

    [Fact]
    public void WindowsElevatedProcessLauncher_RejectsTamperedOrUnsafeSpecWithoutLaunching()
    {
        var checker = new StubPathSecurityChecker(isValid: true);
        var validator = new ServiceScriptValidator(checker, DefaultTrustedDir);
        var launcher = new WindowsElevatedProcessLauncher(validator);

        Assert.True(validator.TryBuildSpec(ServiceManagementOperation.Uninstall, out var validSpec, out _));
        Assert.NotNull(validSpec);

        var tamperedArgsSpec = validSpec! with { Arguments = validSpec.Arguments + " -Force -RemoveData" };
        Assert.Equal(ElevatedLaunchResult.Rejected, launcher.Launch(tamperedArgsSpec, out var tamperedError));
        Assert.False(string.IsNullOrWhiteSpace(tamperedError));

        var noShellExecuteSpec = validSpec with { UseShellExecute = false };
        Assert.Equal(ElevatedLaunchResult.Rejected, launcher.Launch(noShellExecuteSpec, out _));

        var wrongVerbSpec = validSpec with { Verb = "open" };
        Assert.Equal(ElevatedLaunchResult.Rejected, launcher.Launch(wrongVerbSpec, out _));

        var tempScriptSpec = validSpec with
        {
            ScriptPath = Path.Combine(Path.GetTempPath(), "uninstall-service.ps1"),
        };
        Assert.Equal(ElevatedLaunchResult.Rejected, launcher.Launch(tempScriptSpec, out _));
    }

    [Fact]
    public void WindowsServiceStatusProbe_ReportsNotInstalledForMissingServiceAndDetectsStagedScripts()
    {
        using var tempDir = new TempUiDirectory("probe");
        var missingScriptsProbe = new WindowsServiceStatusProbe(
            serviceName: "DeviceControl_NonExistent_" + Guid.NewGuid().ToString("N"),
            trustedScriptsDirectory: tempDir.Root);

        var missingSnapshot = missingScriptsProbe.Probe();
        Assert.Equal(ServiceInstallState.NotInstalled, missingSnapshot.State);
        Assert.False(missingSnapshot.CanControl);
        Assert.False(missingSnapshot.ScriptsStaged);

        File.WriteAllText(tempDir.PathFor("install-service.ps1"), "# dummy");
        File.WriteAllText(tempDir.PathFor("uninstall-service.ps1"), "# dummy");
        File.WriteAllText(tempDir.PathFor("service-install-common.ps1"), "# dummy");

        var stagedSnapshot = missingScriptsProbe.Probe();
        Assert.Equal(ServiceInstallState.NotInstalled, stagedSnapshot.State);
        Assert.False(stagedSnapshot.CanControl);
        Assert.True(stagedSnapshot.ScriptsStaged);
    }

    private static void ApplyStrictAcl(
        string directoryPath,
        string filePath,
        IdentityReference ownerSid,
        IdentityReference usersSid,
        FileSystemRights usersRights)
    {
        var dirInfo = new DirectoryInfo(directoryPath);
        var dirSecurity = new DirectorySecurity();
        dirSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        dirSecurity.AddAccessRule(new FileSystemAccessRule(
            ownerSid,
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        dirSecurity.AddAccessRule(new FileSystemAccessRule(
            usersSid,
            usersRights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        dirInfo.SetAccessControl(dirSecurity);

        var fileInfo = new FileInfo(filePath);
        var fileSecurity = new FileSecurity();
        fileSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        fileSecurity.AddAccessRule(new FileSystemAccessRule(
            ownerSid,
            FileSystemRights.FullControl,
            AccessControlType.Allow));
        fileSecurity.AddAccessRule(new FileSystemAccessRule(
            usersSid,
            usersRights,
            AccessControlType.Allow));
        fileInfo.SetAccessControl(fileSecurity);
    }

    private static DirectorySecurity CreateStrictDirectorySecurity(
        SecurityIdentifier ownerSid,
        SecurityIdentifier usersSid,
        FileSystemRights usersRights)
    {
        var dirSecurity = new DirectorySecurity();
        dirSecurity.SetOwner(ownerSid);
        dirSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        dirSecurity.AddAccessRule(new FileSystemAccessRule(
            ownerSid,
            FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        dirSecurity.AddAccessRule(new FileSystemAccessRule(
            usersSid,
            usersRights,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow));
        return dirSecurity;
    }

    private static FileSecurity CreateStrictFileSecurity(
        SecurityIdentifier ownerSid,
        SecurityIdentifier usersSid,
        FileSystemRights usersRights)
    {
        var fileSecurity = new FileSecurity();
        fileSecurity.SetOwner(ownerSid);
        fileSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        fileSecurity.AddAccessRule(new FileSystemAccessRule(
            ownerSid,
            FileSystemRights.FullControl,
            AccessControlType.Allow));
        fileSecurity.AddAccessRule(new FileSystemAccessRule(
            usersSid,
            usersRights,
            AccessControlType.Allow));
        return fileSecurity;
    }

    private static bool CreateDirectoryJunction(string junctionPath, string targetPath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        using var process = Process.Start(psi);
        if (process is null)
        {
            return false;
        }

        process.WaitForExit();
        return process.ExitCode == 0;
    }

    internal sealed class StubPathSecurityChecker : IPathSecurityChecker
    {
        private readonly bool isValid;
        private readonly string failureReason;

        public StubPathSecurityChecker(bool isValid, string failureReason = "Rejected by stub.")
        {
            this.isValid = isValid;
            this.failureReason = failureReason;
        }

        public int CallCount { get; private set; }

        public bool VerifyAdminOwned(string scriptPath, string trustedScriptsDirectory, out string reason)
        {
            CallCount++;
            reason = isValid ? string.Empty : failureReason;
            return isValid;
        }
    }
}
