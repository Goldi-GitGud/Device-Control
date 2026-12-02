# install-service.ps1 - install or repair the Device Control Windows service.
#
# Run elevated, from 64-bit PowerShell:
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\install\install-service.ps1
#
# What it does, in order:
#   1. publishes src\Service.Windows in Release into a temporary staging folder
#   2. stops an existing DeviceControlService (idempotent repair)
#   3. copies the published files to %ProgramFiles%\DeviceControl\service and stages admin-owned scripts in %ProgramFiles%\DeviceControl\install
#   4. creates %ProgramData%\DeviceControl\{logs,state} and sets the ProgramData ACL
#   5. creates or reconfigures the service (LocalSystem, auto start, recovery)
#   6. starts it and verifies STATE : 4 RUNNING, then prints sc qc / sc qfailure
#
# Use -RepairInstalled to repair an already-installed service from %ProgramFiles%\DeviceControl\install\ without a repository checkout.
# Use -ServiceSourceDir <path> to install or upgrade from a pre-published self-contained service folder (no .NET SDK required).
#
# Every mutating step prints Command / Effect / Reversible / Recovery before it runs.

[CmdletBinding()]
param(
    [string]$RepoRoot,
    [switch]$RepairInstalled,
    [string]$ServiceSourceDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# $PSScriptRoot is empty when the file is not executed as a file: pasted text, a script
# block built from its contents, or a host that does not fill it. Resolving it outside the
# param block means a host that leaves it empty gets a clear message instead of a
# Split-Path binding error.
$scriptDirectory = $PSScriptRoot
if ([string]::IsNullOrEmpty($scriptDirectory) -and -not [string]::IsNullOrEmpty($PSCommandPath)) {
    $scriptDirectory = Split-Path -Parent $PSCommandPath
}

if ([string]::IsNullOrEmpty($scriptDirectory) -or
    -not (Test-Path -LiteralPath (Join-Path $scriptDirectory 'service-install-common.ps1'))) {
    Write-Host ''
    Write-Host ('ERROR: cannot locate this script''s folder. Run it as a file, not as pasted text: ' +
        'powershell -NoProfile -ExecutionPolicy Bypass -File tools\install\install-service.ps1')
    exit 1
}

. (Join-Path $scriptDirectory 'service-install-common.ps1')

$hasServiceSource = -not [string]::IsNullOrWhiteSpace($ServiceSourceDir)
$hasExplicitRepoRoot = $PSBoundParameters.ContainsKey('RepoRoot') -and -not [string]::IsNullOrWhiteSpace($RepoRoot)

if (-not $RepairInstalled.IsPresent -and -not $hasServiceSource -and [string]::IsNullOrEmpty($RepoRoot)) {
    $RepoRoot = Split-Path -Parent (Split-Path -Parent $scriptDirectory)
}

$staging = $null

try {
    if ($RepairInstalled.IsPresent -and $hasServiceSource) {
        throw '-RepairInstalled and -ServiceSourceDir are mutually exclusive.'
    }

    if ($hasExplicitRepoRoot -and $hasServiceSource) {
        throw '-RepoRoot and -ServiceSourceDir are mutually exclusive.'
    }

    if ($hasExplicitRepoRoot -and $RepairInstalled.IsPresent) {
        throw '-RepoRoot and -RepairInstalled are mutually exclusive.'
    }

    Assert-Administrator
    Assert-64BitProcess

    if ($RepairInstalled.IsPresent) {
        if (-not (Test-Path -LiteralPath $script:ServiceExe)) {
            throw ("Installed service executable not found: " + $script:ServiceExe +
                ". Run install-service.ps1 from the repository first.")
        }
    }
    elseif ($hasServiceSource) {
        $ServiceSourceDir = [System.IO.Path]::GetFullPath($ServiceSourceDir)
        if (-not (Test-Path -LiteralPath $ServiceSourceDir -PathType Container)) {
            throw ("Service source directory not found: " + $ServiceSourceDir)
        }

        $sourceExe = Join-Path $ServiceSourceDir $script:ServiceExeName
        if (-not (Test-Path -LiteralPath $sourceExe -PathType Leaf)) {
            throw ("Service source directory is missing " + $script:ServiceExeName + ": " + $ServiceSourceDir)
        }

        $sourceRuntimeConfig = Join-Path $ServiceSourceDir $script:RuntimeConfigName
        $sourceDll = Join-Path $ServiceSourceDir 'DeviceControl.Service.Windows.dll'
        $sourceDeps = Join-Path $ServiceSourceDir 'DeviceControl.Service.Windows.deps.json'
        $hasRuntimeConfig = Test-Path -LiteralPath $sourceRuntimeConfig -PathType Leaf
        $hasSelfContainedDeps = (Test-Path -LiteralPath $sourceDll -PathType Leaf) -and (Test-Path -LiteralPath $sourceDeps -PathType Leaf)
        if (-not $hasRuntimeConfig -and -not $hasSelfContainedDeps) {
            throw ("Service source directory is missing " + $script:RuntimeConfigName +
                " (or self-contained .dll/.deps.json): " + $ServiceSourceDir)
        }
    }
    else {
        $RepoRoot = [System.IO.Path]::GetFullPath($RepoRoot)
        if (-not (Test-Path -LiteralPath (Join-Path $RepoRoot 'src\Service.Windows\Service.Windows.csproj'))) {
            throw ("Repository root does not contain src\Service.Windows: " + $RepoRoot +
                ". Pass -RepoRoot <path to the project folder>.")
        }
    }

    Write-Host ''
    Write-Host 'Device Control Service - install / repair'
    Write-Host ('Service name : ' + $script:ServiceName)
    Write-Host ('Display name : ' + $script:ServiceDisplayName)
    Write-Host ('Binary       : ' + $script:ServiceExe)
    Write-Host ('Scripts root : ' + $script:InstallScriptsRoot)
    Write-Host ('Data root    : ' + $script:ProgramDataRoot)
    Write-Host ('Log file     : ' + (Join-Path $script:LogDirectory 'service.log'))
    Write-Host ('State file   : ' + $script:StateFile)
    if ($RepairInstalled.IsPresent) {
        Write-Host 'Mode         : RepairInstalled'
    }
    elseif ($hasServiceSource) {
        Write-Host ('Mode         : ServiceSourceDir')
        Write-Host ('Source dir   : ' + $ServiceSourceDir)
    }
    else {
        Write-Host ('Repository   : ' + $RepoRoot)
    }

    if (-not $RepairInstalled.IsPresent) {
        # 1. Obtain service binaries (either pre-published ServiceSourceDir or dotnet publish).
        if ($hasServiceSource) {
            $serviceSourcePath = $ServiceSourceDir
        }
        else {
            $staging = Publish-Service -RepoRoot $RepoRoot
            $serviceSourcePath = $staging
        }

        # 2. Stop an existing service before replacing its binary.
        Write-Safety `
            -Command ("sc.exe stop " + $script:ServiceName + " (only if installed and not stopped)") `
            -Effect "Releases the installed executable so the repair can replace it." `
            -Reversible ("yes - sc.exe start " + $script:ServiceName) `
            -Recovery ("sc.exe start " + $script:ServiceName)
        Stop-ServiceIfPresent

        # 3. Copy the published output to the stable Program Files path.
        Write-Safety `
            -Command ("Copy-Item " + $serviceSourcePath + "\* " + $script:InstallRoot + " -Recurse -Force") `
            -Effect "Places the service executable and its runtime files at the stable install path." `
            -Reversible "yes - uninstall-service.ps1 removes the folder" `
            -Recovery "re-run install-service.ps1"
        $installedExe = Copy-ServiceFiles -Staging $serviceSourcePath
        Write-Host ('Installed binary: ' + $installedExe)

        # 3b. Stage admin-owned installer scripts in Program Files.
        Write-Safety `
            -Command ("Copy-InstallScripts -SourceDirectory `"" + $scriptDirectory + "`"") `
            -Effect "Stages install/uninstall scripts under %ProgramFiles%\DeviceControl\install with admin-only write ACLs." `
            -Reversible "yes - uninstall-service.ps1 removes the install scripts folder" `
            -Recovery "re-run install-service.ps1"
        Copy-InstallScripts -SourceDirectory $scriptDirectory
    }
    else {
        # 1-2. Repair mode: skip publish & copy, stop existing service before re-applying ACLs and config.
        Write-Safety `
            -Command ("sc.exe stop " + $script:ServiceName + " (only if installed and not stopped)") `
            -Effect "Stops the installed service before repairing directory ACLs and service registration." `
            -Reversible ("yes - sc.exe start " + $script:ServiceName) `
            -Recovery ("sc.exe start " + $script:ServiceName)
        Stop-ServiceIfPresent
    }

    # 4. Program Files ACL: SYSTEM/Administrators FullControl, Users read+execute.
    Write-Safety `
        -Command ("icacls `"" + $script:InstallRoot + "`" /inheritance:r /grant:r ...") `
        -Effect "Only SYSTEM and Administrators can modify the service binary; Users can read and execute it." `
        -Reversible "yes - the ACL is re-created by this script" `
        -Recovery "re-run install-service.ps1"
    Set-DirectoryAcl -Path $script:InstallRoot

    if ($RepairInstalled.IsPresent -and (Test-Path -LiteralPath $script:InstallScriptsRoot)) {
        Write-Safety `
            -Command ("icacls `"" + $script:InstallScriptsRoot + "`" /inheritance:r /grant:r ...") `
            -Effect "Only SYSTEM and Administrators can modify the staged install scripts; Users can read and execute them." `
            -Reversible "yes - the ACL is re-created by this script" `
            -Recovery "re-run install-service.ps1 -RepairInstalled"
        Set-DirectoryAcl -Path $script:InstallScriptsRoot
    }

    # 5. ProgramData layout and ACL (TASKS.md, M2-1).
    foreach ($directory in @($script:ProgramDataRoot, $script:LogDirectory, $script:StateDirectory)) {
        Write-Safety `
            -Command ("icacls `"" + $directory + "`" /inheritance:r /grant:r ...") `
            -Effect "Disables inheritance and grants SYSTEM/Administrators FullControl, BUILTIN\Users read-only." `
            -Reversible "yes - uninstall-service.ps1 -RemoveData removes the tree" `
            -Recovery "re-run install-service.ps1"
        Set-DirectoryAcl -Path $directory
    }

    Write-Host ''
    Write-Host 'ACL proof:'
    Show-AclProof -Path $script:ProgramDataRoot
    Show-AclProof -Path $script:InstallRoot
    if (Test-Path -LiteralPath $script:InstallScriptsRoot) {
        Show-AclProof -Path $script:InstallScriptsRoot
    }

    # 6. Create or reconfigure the service registration.
    $exists = (Get-ServiceState) -ne 'Absent'
    # Escape embedded quotes around ServiceExe so CommandLineToArgvW/sc.exe preserves literal quotes
    # in lpBinaryPathName when paths contain spaces (mitigates unquoted service path CWE-428).
    $quotedBinPath = '"\"' + $script:ServiceExe + '\""'
    $quotedDisplay = '"' + $script:ServiceDisplayName + '"'

    if (-not $exists) {
        Write-Safety `
            -Command ("sc.exe create " + $script:ServiceName + " type= own binPath= " + $quotedBinPath + " obj= LocalSystem start= auto DisplayName= " + $quotedDisplay) `
            -Effect "Registers the service to run as LocalSystem and start automatically at boot." `
            -Reversible "yes - uninstall-service.ps1 deletes it" `
            -Recovery ("sc.exe delete " + $script:ServiceName)

        $create = Invoke-Native 'sc.exe' @(
            'create', $script:ServiceName, 'type=', 'own',
            'binPath=', $quotedBinPath, 'obj=', 'LocalSystem', 'start=', 'auto',
            'DisplayName=', $quotedDisplay
        )
        if ($create.ExitCode -ne 0) {
            throw ("sc.exe create failed with exit code " + $create.ExitCode + ".")
        }
    }
    else {
        Write-Safety `
            -Command ("sc.exe config " + $script:ServiceName + " binPath= " + $quotedBinPath + " obj= LocalSystem start= auto DisplayName= " + $quotedDisplay) `
            -Effect "Repairs an existing registration instead of failing: same binary path, account, start mode, and display name." `
            -Reversible "yes - uninstall-service.ps1 deletes it" `
            -Recovery ("sc.exe delete " + $script:ServiceName)

        $config = Invoke-Native 'sc.exe' @(
            'config', $script:ServiceName,
            'binPath=', $quotedBinPath, 'obj=', 'LocalSystem', 'start=', 'auto',
            'DisplayName=', $quotedDisplay
        )
        if ($config.ExitCode -ne 0) {
            throw ("sc.exe config failed with exit code " + $config.ExitCode + ".")
        }
    }

    Write-Safety `
        -Command ("sc.exe description " + $script:ServiceName + " `"" + $script:ServiceDescription + "`"") `
        -Effect "Sets the service description shown in services.msc." `
        -Reversible "yes - sc.exe description can be changed again" `
        -Recovery "re-run install-service.ps1"
    $description = Invoke-Native 'sc.exe' @(
        'description', $script:ServiceName, ('"' + $script:ServiceDescription + '"')
    )
    if ($description.ExitCode -ne 0) {
        throw ("sc.exe description failed with exit code " + $description.ExitCode + ".")
    }

    # 7. Recovery: restart after 5 s, 10 s, and 30 s; reset the failure count after a day.
    Write-Safety `
        -Command ("sc.exe failure " + $script:ServiceName + " reset= 86400 actions= restart/5000/restart/10000/restart/30000") `
        -Effect "Configures the SCM to restart the service after a crash with 5 s, 10 s, then 30 s delays." `
        -Reversible "yes - sc.exe failure can be changed again" `
        -Recovery ("sc.exe failure " + $script:ServiceName + " reset= 0 actions= ") 
    $failure = Invoke-Native 'sc.exe' @(
        'failure', $script:ServiceName,
        'reset=', '86400',
        'actions=', 'restart/5000/restart/10000/restart/30000'
    )
    if ($failure.ExitCode -ne 0) {
        throw ("sc.exe failure failed with exit code " + $failure.ExitCode + ".")
    }

    # 8. Start and verify.
    Write-Safety `
        -Command ("sc.exe start " + $script:ServiceName) `
        -Effect "Starts the service now; it also starts automatically at the next boot." `
        -Reversible ("yes - sc.exe stop " + $script:ServiceName) `
        -Recovery ("sc.exe stop " + $script:ServiceName)
    $start = Invoke-Native 'sc.exe' @('start', $script:ServiceName)
    if ($start.ExitCode -ne 0 -and $start.ExitCode -ne 1056) {
        throw ("sc.exe start failed with exit code " + $start.ExitCode + ".")
    }

    if (-not (Wait-ServiceState 'RUNNING' 30)) {
        throw ("Service " + $script:ServiceName + " did not reach RUNNING within 30 seconds.")
    }

    $query = Invoke-Native 'sc.exe' @('query', $script:ServiceName)
    if ($query.Output -notmatch 'STATE\s*:\s*4\s+RUNNING') {
        throw ("sc.exe query did not report STATE : 4 RUNNING." + [Environment]::NewLine + $query.Output)
    }

    $qc = Invoke-Native 'sc.exe' @('qc', $script:ServiceName)
    if ($qc.Output -notmatch 'SERVICE_START_NAME\s*:\s*LocalSystem') {
        throw ("sc.exe qc did not report LocalSystem." + [Environment]::NewLine + $qc.Output)
    }

    if ($qc.Output -notmatch 'START_TYPE\s*:\s*2\s+AUTO_START') {
        throw ("sc.exe qc did not report AUTO_START." + [Environment]::NewLine + $qc.Output)
    }

    $expectedQuotedBinary = '"' + $script:ServiceExe + '"'
    if ($qc.Output -notmatch ('BINARY_PATH_NAME\s*:\s*' + [regex]::Escape($expectedQuotedBinary))) {
        throw ("sc.exe qc did not report a quoted BINARY_PATH_NAME (" + $expectedQuotedBinary + ")." + [Environment]::NewLine + $qc.Output)
    }

    $qfailure = Invoke-Native 'sc.exe' @('qfailure', $script:ServiceName)
    if ($qfailure.Output -notmatch 'RESTART' -or $qfailure.Output -notmatch '86400') {
        throw ("sc.exe qfailure did not report the restart actions and 86400 s reset." + [Environment]::NewLine + $qfailure.Output)
    }

    Write-Host ''
    Write-Host 'Install complete.'
    Write-Host ('Service state: ' + (Get-ServiceState))
    Write-Host ('Process id   : ' + (Get-ServiceProcessId))
    exit 0
}
catch {
    Write-Host ''
    Write-Host ('ERROR: ' + $_.Exception.Message)
    exit 1
}
finally {
    if ($null -ne $staging -and (Test-Path -LiteralPath $staging)) {
        Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    }
}
