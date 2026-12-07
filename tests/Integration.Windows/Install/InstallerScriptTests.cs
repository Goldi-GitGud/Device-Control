using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using DeviceControl.App.Windows.Ui.FirstRun;
using Xunit;

namespace DeviceControl.Integration.Windows.Install;

public sealed class InstallerScriptTests
{
    private static readonly string[] AllPowerShellScriptRelativePaths =
    [
        @"tools\install\service-install-common.ps1",
        @"tools\install\install-service.ps1",
        @"tools\install\uninstall-service.ps1",
        @"installer\build-release.ps1",
        @"installer\install.ps1",
        @"installer\uninstall.ps1",
    ];

    private static readonly string[] ForbiddenNetworkMarkers =
    [
        "Invoke-WebRequest",
        "Invoke-RestMethod",
        "Start-BitsTransfer",
        "System.Net.Http",
        "HttpClient",
        "WebClient",
        "curl",
        "wget",
        "iwr",
        "irm",
        "http://",
        "https://",
    ];

    [Fact]
    public void AllDeliverableFiles_ExistInExpectedLocations()
    {
        var repoRoot = FindRepoRoot();

        foreach (var relativePath in AllPowerShellScriptRelativePaths)
        {
            var fullPath = Path.Combine(repoRoot, relativePath);
            Assert.True(File.Exists(fullPath), $"Missing required PowerShell script: '{fullPath}'.");
        }

        var readmePath = Path.Combine(repoRoot, "installer", "README-INSTALL.txt");
        Assert.True(File.Exists(readmePath), $"Missing installer README: '{readmePath}'.");
    }

    [Fact]
    public void AllInstallerAndServiceScripts_ParseWithZeroPowerShellAstErrors()
    {
        var repoRoot = FindRepoRoot();

        foreach (var relativePath in AllPowerShellScriptRelativePaths)
        {
            var fullPath = Path.Combine(repoRoot, relativePath);
            var (exitCode, output) = RunPowerShellCommand(
                $"$tokens = $null; $errors = $null; " +
                $"[void][System.Management.Automation.Language.Parser]::ParseFile('{EscapeSingleQuoted(fullPath)}', [ref]$tokens, [ref]$errors); " +
                $"if ($errors.Count -gt 0) {{ $errors | ForEach-Object {{ Write-Error $_.ToString() }}; exit 2 }}; " +
                $"if ($tokens.Count -eq 0) {{ Write-Error 'No tokens parsed'; exit 3 }}; " +
                $"Write-Output ('OK:' + $tokens.Count)");

            Assert.True(
                exitCode == 0,
                $"PowerShell AST parse failed for '{relativePath}' (exit {exitCode}): {output}");
            Assert.Contains("OK:", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AllInstallerAndServiceScripts_ContainNoNetworkOrTelemetryCalls()
    {
        var repoRoot = FindRepoRoot();

        foreach (var relativePath in AllPowerShellScriptRelativePaths)
        {
            var fullPath = Path.Combine(repoRoot, relativePath);
            var content = File.ReadAllText(fullPath);

            foreach (var marker in ForbiddenNetworkMarkers)
            {
                var pattern = marker.Contains("://", StringComparison.Ordinal)
                    ? Regex.Escape(marker)
                    : $@"\b{Regex.Escape(marker)}\b";

                Assert.False(
                    Regex.IsMatch(content, pattern, RegexOptions.IgnoreCase),
                    $"Forbidden network/telemetry marker '{marker}' found in '{relativePath}'.");
            }

            // Also verify via PowerShell AST that no CommandAst invokes a forbidden network command.
            var (exitCode, output) = RunPowerShellCommand(
                $"$tokens = $null; $errors = $null; " +
                $"$ast = [System.Management.Automation.Language.Parser]::ParseFile('{EscapeSingleQuoted(fullPath)}', [ref]$tokens, [ref]$errors); " +
                $"$cmds = $ast.FindAll({{ param($n) $n -is [System.Management.Automation.Language.CommandAst] }}, $true) | " +
                $"ForEach-Object {{ $_.GetCommandName() }} | Where-Object {{ $_ }}; " +
                $"$bad = $cmds | Where-Object {{ $_ -in @('Invoke-WebRequest','Invoke-RestMethod','Start-BitsTransfer','curl','wget','iwr','irm') }}; " +
                $"if ($bad) {{ Write-Error ('Forbidden commands: ' + ($bad -join ', ')); exit 2 }}");

            Assert.True(
                exitCode == 0,
                $"AST command inspection failed for '{relativePath}' (exit {exitCode}): {output}");
        }
    }

    [Fact]
    public void AllInstallerAndServiceScripts_EnforceStrictModeAndErrorActionStop()
    {
        var repoRoot = FindRepoRoot();

        foreach (var relativePath in AllPowerShellScriptRelativePaths)
        {
            var content = File.ReadAllText(Path.Combine(repoRoot, relativePath));
            Assert.Contains("Set-StrictMode -Version Latest", content, StringComparison.Ordinal);
            Assert.Contains("$ErrorActionPreference = 'Stop'", content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ServiceInstallScripts_PreserveBackwardsCompatibilityAndAddServiceSourceDir()
    {
        var repoRoot = FindRepoRoot();

        var commonContent = File.ReadAllText(Path.Combine(repoRoot, @"tools\install\service-install-common.ps1"));
        Assert.Contains("$script:ServiceName", commonContent, StringComparison.Ordinal);
        Assert.Contains("$script:InstallParent", commonContent, StringComparison.Ordinal);
        Assert.Contains("$script:AppInstallRoot", commonContent, StringComparison.Ordinal);
        Assert.Contains("$script:InstallRoot", commonContent, StringComparison.Ordinal);
        Assert.Contains("$script:InstallScriptsRoot", commonContent, StringComparison.Ordinal);
        Assert.Contains("function Set-DirectoryAcl", commonContent, StringComparison.Ordinal);
        Assert.Contains("function Copy-InstallScripts", commonContent, StringComparison.Ordinal);
        Assert.Contains("/inheritance:r", commonContent, StringComparison.Ordinal);
        Assert.Contains("*S-1-5-18:(OI)(CI)F", commonContent, StringComparison.Ordinal);
        Assert.Contains("*S-1-5-32-544:(OI)(CI)F", commonContent, StringComparison.Ordinal);
        Assert.Contains("*S-1-5-32-545:(OI)(CI)RX", commonContent, StringComparison.Ordinal);

        var installServiceContent = File.ReadAllText(Path.Combine(repoRoot, @"tools\install\install-service.ps1"));
        Assert.Contains("[string]$RepoRoot", installServiceContent, StringComparison.Ordinal);
        Assert.Contains("[switch]$RepairInstalled", installServiceContent, StringComparison.Ordinal);
        Assert.Contains("[string]$ServiceSourceDir", installServiceContent, StringComparison.Ordinal);
        Assert.Contains("mutually exclusive", installServiceContent, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Assert-Administrator", installServiceContent, StringComparison.Ordinal);
        Assert.Contains("Assert-64BitProcess", installServiceContent, StringComparison.Ordinal);
        Assert.Contains("Copy-InstallScripts -SourceDirectory $scriptDirectory", installServiceContent, StringComparison.Ordinal);
        Assert.Contains(@"STATE\s*:\s*4\s+RUNNING", installServiceContent, StringComparison.Ordinal);
        Assert.Contains("""'"\"' + $script:ServiceExe + '\""'""", installServiceContent, StringComparison.Ordinal);
        Assert.Contains("BINARY_PATH_NAME", installServiceContent, StringComparison.Ordinal);

        var uninstallServiceContent = File.ReadAllText(Path.Combine(repoRoot, @"tools\install\uninstall-service.ps1"));
        Assert.Contains("exit 2", uninstallServiceContent, StringComparison.Ordinal);
        Assert.Contains("Get-StateFilePresent", uninstallServiceContent, StringComparison.Ordinal);
        Assert.Contains("$script:InstallRoot", uninstallServiceContent, StringComparison.Ordinal);
        Assert.Contains("$script:InstallScriptsRoot", uninstallServiceContent, StringComparison.Ordinal);
        Assert.Contains("$remainingEntries.Count -eq 0", uninstallServiceContent, StringComparison.Ordinal);
    }

    [Fact]
    public void InstallerPackageScripts_EnforceSecurityAndUpgradeContracts()
    {
        var repoRoot = FindRepoRoot();

        var buildReleaseContent = File.ReadAllText(Path.Combine(repoRoot, @"installer\build-release.ps1"));
        Assert.Contains("[string]$Version = '1.5.0'", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("PublishReadyToRun=true", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("[string]$OutputDir", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("[switch]$SkipTests", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("DeviceControl.sln", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("Core.Tests", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("Integration.Windows", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("--self-contained", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("win-x64", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("-p:Version=", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("Compress-Archive", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("SHA256SUMS.txt", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("ToLowerInvariant()", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("Get-Process -Name 'DeviceControl.App.Windows', 'DeviceControl.Service.Windows'", buildReleaseContent, StringComparison.Ordinal);
        Assert.Contains("StartsWith($repoRootPrefix", buildReleaseContent, StringComparison.Ordinal);

        var installContent = File.ReadAllText(Path.Combine(repoRoot, @"installer\install.ps1"));
        Assert.Contains("Assert-Administrator", installContent, StringComparison.Ordinal);
        Assert.Contains("Assert-64BitProcess", installContent, StringComparison.Ordinal);
        Assert.Contains("--shutdown", installContent, StringComparison.Ordinal);
        Assert.Contains("Set-DirectoryAcl", installContent, StringComparison.Ordinal);
        Assert.Contains("-ServiceSourceDir", installContent, StringComparison.Ordinal);
        Assert.Contains("WScript.Shell", installContent, StringComparison.Ordinal);
        Assert.Contains("Device Control.lnk", installContent, StringComparison.Ordinal);
        Assert.Contains(@"HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\DeviceControl", installContent, StringComparison.Ordinal);
        Assert.Contains("DisplayIcon", installContent, StringComparison.Ordinal);
        Assert.Contains(@"System32\WindowsPowerShell\v1.0\powershell.exe", installContent, StringComparison.Ordinal);
        Assert.Contains(@"Software\Microsoft\Windows\CurrentVersion\Run", installContent, StringComparison.Ordinal);
        Assert.Contains("DeviceControl.App.Windows.exe", installContent, StringComparison.Ordinal);
        Assert.Contains("config.json", installContent, StringComparison.Ordinal);
        Assert.Contains("theme.json", installContent, StringComparison.Ordinal);
        Assert.Contains("Zone.Identifier", installContent, StringComparison.Ordinal);
        Assert.Contains("explorer.exe", installContent, StringComparison.Ordinal);
        Assert.Contains("WARNING: Installation completed and DeviceControlService is RUNNING", installContent, StringComparison.Ordinal);
        Assert.Contains("Unblock-File", installContent, StringComparison.Ordinal);

        var uninstallContent = File.ReadAllText(Path.Combine(repoRoot, @"installer\uninstall.ps1"));
        Assert.Contains("Assert-Administrator", uninstallContent, StringComparison.Ordinal);
        Assert.Contains("Assert-64BitProcess", uninstallContent, StringComparison.Ordinal);
        Assert.Contains("--shutdown", uninstallContent, StringComparison.Ordinal);
        Assert.Contains("uninstall-service.ps1", uninstallContent, StringComparison.Ordinal);
        Assert.Contains("Device Control.lnk", uninstallContent, StringComparison.Ordinal);
        Assert.Contains(@"HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\DeviceControl", uninstallContent, StringComparison.Ordinal);
        Assert.Contains(@"Software\Microsoft\Windows\CurrentVersion\Run", uninstallContent, StringComparison.Ordinal);
        Assert.Contains("-RemoveUserData", uninstallContent, StringComparison.Ordinal);
        Assert.Contains("Set-Location -LiteralPath $env:SystemRoot", uninstallContent, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildReleaseScript_RejectsInvalidVersionBeforeMutatingOutputDir()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "installer", "build-release.ps1");
        var unusedOutputDir = Path.Combine(Path.GetTempPath(), "dc-invalid-release-" + Guid.NewGuid().ToString("N"));

        try
        {
            var (exitCode, output) = RunPowerShellFile(
                scriptPath,
                $"-Version \"not-a-semver\" -OutputDir \"{unusedOutputDir}\" -SkipTests");

            Assert.Equal(1, exitCode);
            Assert.Contains("Invalid -Version", output, StringComparison.Ordinal);
            Assert.False(Directory.Exists(unusedOutputDir));
        }
        finally
        {
            if (Directory.Exists(unusedOutputDir))
            {
                Directory.Delete(unusedOutputDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ReadmeInstall_DocumentsElevatedInstallUpgradeAndUninstall()
    {
        var repoRoot = FindRepoRoot();
        var readmePath = Path.Combine(repoRoot, "installer", "README-INSTALL.txt");
        var content = File.ReadAllText(readmePath);

        Assert.Contains("install.ps1", content, StringComparison.Ordinal);
        Assert.Contains("uninstall.ps1", content, StringComparison.Ordinal);
        Assert.Contains("config.json", content, StringComparison.Ordinal);
        Assert.Contains("-Force", content, StringComparison.Ordinal);
        Assert.Contains("-RemoveData", content, StringComparison.Ordinal);
        Assert.Contains("-RemoveUserData", content, StringComparison.Ordinal);
        Assert.Contains("SHA256", content, StringComparison.Ordinal);
        Assert.Contains("Unblock-File", content, StringComparison.Ordinal);
    }

    [Fact]
    public void VmCrashMatrixScript_PreservesArraysUnderStrictModeAndRequiresConfirmSwitch()
    {
        var repoRoot = FindRepoRoot();
        var scriptPath = Path.Combine(repoRoot, "tools", "vm-harness", "Invoke-VmCrashMatrix.ps1");
        Assert.True(File.Exists(scriptPath), $"Missing VM crash harness script: '{scriptPath}'.");

        var content = File.ReadAllText(scriptPath);
        Assert.DoesNotMatch(@"=\s*(Get-AppProcess|Get-CorruptStateFiles)\b", content);
        Assert.DoesNotContain("return , @(", content, StringComparison.Ordinal);
        Assert.Contains("= @(Get-AppProcess", content, StringComparison.Ordinal);
        Assert.Contains("= @(Get-CorruptStateFiles", content, StringComparison.Ordinal);

        var (astExit, astOut) = RunPowerShellCommand(
            $"$tokens = $null; $errors = $null; " +
            $"[void][System.Management.Automation.Language.Parser]::ParseFile('{EscapeSingleQuoted(scriptPath)}', [ref]$tokens, [ref]$errors); " +
            $"if ($errors.Count -gt 0) {{ $errors | ForEach-Object {{ Write-Error $_.ToString() }}; exit 2 }}; " +
            $"Write-Output ('OK:' + $tokens.Count)");
        Assert.Equal(0, astExit);
        Assert.Contains("OK:", astOut, StringComparison.Ordinal);

        var (guardExit, guardOutput) = RunPowerShellFile(scriptPath, "-Scenario AppKill");
        Assert.Equal(1, guardExit);
        Assert.Contains("Refusing to run without -ConfirmDisposableVm", guardOutput, StringComparison.Ordinal);

        var tempRoot = Path.Combine(Path.GetTempPath(), "dc-vm-harness-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var fakeStatePath = Path.Combine(tempRoot, "state.json");
            var psCommand =
                "Set-StrictMode -Version Latest; " +
                "$ErrorActionPreference = 'Stop'; " +
                "$tokens = $null; $errors = $null; " +
                $"$ast = [System.Management.Automation.Language.Parser]::ParseFile('{EscapeSingleQuoted(scriptPath)}', [ref]$tokens, [ref]$errors); " +
                "if ($errors.Count -gt 0) { throw 'Unexpected parse errors.' }; " +
                "$funcs = $ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and ($n.Name -in @('Get-AppProcess', 'Get-CorruptStateFiles')) }, $true); " +
                "if ($funcs.Count -ne 2) { throw ('Expected 2 helper ASTs, found ' + $funcs.Count) }; " +
                "foreach ($f in $funcs) { Invoke-Expression $f.Extent.Text }; " +
                "$noProcs = @(Get-AppProcess -ExecutablePath 'C:\\nonexistent\\DeviceControl_DoesNotExist_12345.exe'); " +
                "if ($noProcs.Count -ne 0) { throw ('Expected 0 procs, got ' + $noProcs.Count) }; " +
                $"$c0 = @(Get-CorruptStateFiles -Path '{EscapeSingleQuoted(fakeStatePath)}'); " +
                "$n0 = ($c0 | ForEach-Object { $_.Name }) -join ','; " +
                "if ($c0.Count -ne 0 -or $n0 -ne '') { throw ('Expected 0 corrupt files, got ' + $c0.Count + ':' + $n0) }; " +
                $"Set-Content -LiteralPath '{EscapeSingleQuoted(Path.Combine(tempRoot, "state.corrupt-1.json"))}' -Value 'x'; " +
                $"$c1 = @(Get-CorruptStateFiles -Path '{EscapeSingleQuoted(fakeStatePath)}'); " +
                "$n1 = ($c1 | ForEach-Object { $_.Name }) -join ','; " +
                "if ($c1.Count -ne 1 -or $n1 -ne 'state.corrupt-1.json') { throw ('Expected 1 corrupt file, got ' + $c1.Count + ':' + $n1) }; " +
                $"Set-Content -LiteralPath '{EscapeSingleQuoted(Path.Combine(tempRoot, "state.corrupt-2.json"))}' -Value 'y'; " +
                $"$c2 = @(Get-CorruptStateFiles -Path '{EscapeSingleQuoted(fakeStatePath)}'); " +
                "$n2 = (($c2 | ForEach-Object { $_.Name } | Sort-Object) -join ','); " +
                "if ($c2.Count -ne 2 -or $n2 -ne 'state.corrupt-1.json,state.corrupt-2.json') { throw ('Expected 2 corrupt files, got ' + $c2.Count + ':' + $n2) }; " +
                "Write-Output 'STRICT_OK'";

            var (strictExit, strictOutput) = RunPowerShellCommand(psCommand);
            Assert.True(strictExit == 0, $"StrictMode helper test failed (exit {strictExit}): {strictOutput}");
            Assert.Contains("STRICT_OK", strictOutput, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DeviceControl.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate DeviceControl.sln above AppContext.BaseDirectory.");
    }

    private static string EscapeSingleQuoted(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static (int ExitCode, string Output) RunPowerShellCommand(string command)
    {
        var encodedCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        return RunPowerShell($"-NoProfile -NonInteractive -EncodedCommand {encodedCommand}");
    }

    private static (int ExitCode, string Output) RunPowerShellFile(string scriptPath, string scriptArguments)
    {
        return RunPowerShell($"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\" {scriptArguments}");
    }

    private static (int ExitCode, string Output) RunPowerShell(string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ServiceScriptValidator.PowerShellExecutablePath,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start powershell.exe.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();

        if (!process.WaitForExit(15_000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best effort cleanup on timeout.
            }

            throw new TimeoutException("Timed out waiting for powershell.exe.");
        }

        return (process.ExitCode, stdout + Environment.NewLine + stderr);
    }

    [Fact]
    public void ServiceInstallScripts_BinPathPreservesLiteralQuotesThroughCommandLineToArgvW()
    {
        var repoRoot = FindRepoRoot();
        var installServiceContent = File.ReadAllText(Path.Combine(repoRoot, @"tools\install\install-service.ps1"));
        Assert.Contains("$quotedBinPath = '\"\\\"' + $script:ServiceExe + '\\\"\"'", installServiceContent, StringComparison.Ordinal);

        const string exePath = @"C:\Program Files\DeviceControl\service\DeviceControl.Service.Windows.exe";
        var quotedBinPath = "\"\\\"" + exePath + "\\\"\"";
        var commandLine =
            "\"sc.exe\" create DeviceControlService type= own binPath= "
            + quotedBinPath
            + " obj= LocalSystem start= auto DisplayName= \"Device Control Service\"";

        var argv = SplitCommandLine(commandLine);
        Assert.Equal(13, argv.Length);
        Assert.Equal("binPath=", argv[5]);
        Assert.Equal("\"" + exePath + "\"", argv[6]);
        Assert.Equal("DisplayName=", argv[11]);
        Assert.Equal("Device Control Service", argv[12]);
    }

    private static string[] SplitCommandLine(string commandLine)
    {
        var argvPtr = CommandLineToArgvW(commandLine, out var count);
        Assert.True(argvPtr != IntPtr.Zero && count > 0, "CommandLineToArgvW failed.");

        try
        {
            var args = new string[count];
            for (var i = 0; i < count; i++)
            {
                var argPtr = Marshal.ReadIntPtr(argvPtr, i * IntPtr.Size);
                args[i] = Marshal.PtrToStringUni(argPtr) ?? string.Empty;
            }

            return args;
        }
        finally
        {
            _ = LocalFree(argvPtr);
        }
    }

    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
