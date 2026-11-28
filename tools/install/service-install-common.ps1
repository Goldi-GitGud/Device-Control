# service-install-common.ps1 - shared helpers for install-service.ps1 and uninstall-service.ps1.
#
# Every mutating helper prints a Command / Effect / Reversible / Recovery block before it
# runs, so an owner can read the script and know exactly what it will do. Nothing here is
# executed by dot-sourcing this file; the two entry scripts call the helpers explicitly.
#
# Names fixed at M2-1 (TASKS.md):
#   service name   DeviceControlService
#   display name   Device Control Service
#   log file       %ProgramData%\DeviceControl\logs\service.log
#   state file     %ProgramData%\DeviceControl\state\state.json

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:ServiceName        = 'DeviceControlService'
$script:ServiceDisplayName = 'Device Control Service'
$script:ServiceDescription = 'Runs Device Control privileged device actions in session 0.'
$script:ServiceExeName     = 'DeviceControl.Service.Windows.exe'
$script:RuntimeConfigName  = 'DeviceControl.Service.Windows.runtimeconfig.json'
$script:InstallParent      = Join-Path $env:ProgramFiles 'DeviceControl'
$script:AppInstallRoot     = Join-Path $script:InstallParent 'app'
$script:InstallRoot        = Join-Path $script:InstallParent 'service'
$script:InstallScriptsRoot = Join-Path $script:InstallParent 'install'
$script:ServiceExe         = Join-Path $script:InstallRoot $script:ServiceExeName
$script:ProgramDataRoot    = Join-Path $env:ProgramData 'DeviceControl'
$script:LogDirectory       = Join-Path $script:ProgramDataRoot 'logs'
$script:StateDirectory     = Join-Path $script:ProgramDataRoot 'state'
$script:StateFile          = Join-Path $script:StateDirectory 'state.json'

function Write-Safety {
    param(
        [Parameter(Mandatory = $true)][string]$Command,
        [Parameter(Mandatory = $true)][string]$Effect,
        [Parameter(Mandatory = $true)][string]$Reversible,
        [Parameter(Mandatory = $true)][string]$Recovery
    )

    Write-Host ''
    Write-Host ("Command   : " + $Command)
    Write-Host ("Effect    : " + $Effect)
    Write-Host ("Reversible: " + $Reversible)
    Write-Host ("Recovery  : " + $Recovery)
}

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw ("This script must run elevated (Run as administrator). It installs or removes a " +
            "Windows service and changes the ProgramData ACL. Nothing has been changed.")
    }
}

function Assert-64BitProcess {
    if (-not [Environment]::Is64BitProcess) {
        throw ("Run this script from 64-bit PowerShell. A 32-bit shell resolves " +
            "%ProgramFiles% to Program Files (x86), which is not the service location.")
    }
}

function Invoke-Native {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )

    # ProcessStartInfo joins the array with spaces and passes the string verbatim, so the
    # caller controls quoting. This avoids PowerShell 5.1's native-argument re-quoting,
    # which corrupts sc.exe's binPath= value when the path contains spaces.
    $display = $FilePath + ' ' + ($Arguments -join ' ')
    Write-Host ("RUN " + $display)

    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $FilePath
    $startInfo.Arguments = ($Arguments -join ' ')
    $startInfo.UseShellExecute = $false
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.CreateNoWindow = $true

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    [void]$process.Start()
    $stdout = $process.StandardOutput.ReadToEnd()
    $stderr = $process.StandardError.ReadToEnd()
    $process.WaitForExit()
    $code = $process.ExitCode
    $process.Dispose()

    $output = $stdout
    if ($stderr.Length -gt 0) {
        $output = $output + $stderr
    }

    $trimmed = $output.Trim()
    if ($trimmed.Length -gt 0) {
        Write-Host $trimmed
    }

    return [pscustomobject]@{
        Command  = $display
        ExitCode = $code
        Output   = $output
    }
}

function Get-ServiceState {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = (& sc.exe query $script:ServiceName 2>&1 | Out-String)
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }

    if ($code -ne 0) {
        return 'Absent'
    }

    if ($output -match 'STATE\s*:\s*\d+\s+(\S+)') {
        return $Matches[1].ToUpperInvariant()
    }

    return 'Unknown'
}

function Get-ServiceProcessId {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = (& sc.exe queryex $script:ServiceName 2>&1 | Out-String)
    }
    finally {
        $ErrorActionPreference = $previous
    }

    if ($output -match 'PID\s*:\s*(\d+)') {
        return [int]$Matches[1]
    }

    return 0
}

function Wait-ServiceState {
    param(
        [Parameter(Mandatory = $true)][string]$Want,
        [int]$TimeoutSeconds = 30
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $state = Get-ServiceState
        if ($state -eq $Want) {
            return $true
        }

        if ($state -eq 'Absent' -and $Want -ne 'Absent') {
            return $false
        }

        Start-Sleep -Milliseconds 500
    }

    return $false
}

function Stop-ServiceIfPresent {
    $state = Get-ServiceState
    if ($state -eq 'Absent') {
        Write-Host ("Service " + $script:ServiceName + " is not installed; nothing to stop.")
        return
    }

    if ($state -eq 'STOPPED') {
        Write-Host ("Service " + $script:ServiceName + " is already stopped.")
        return
    }

    Write-Safety `
        -Command ("sc.exe stop " + $script:ServiceName) `
        -Effect "Asks the SCM to send STOP; the service stops its workers and reports STOPPED." `
        -Reversible ("yes - sc.exe start " + $script:ServiceName) `
        -Recovery ("sc.exe start " + $script:ServiceName)

    $result = Invoke-Native 'sc.exe' @('stop', $script:ServiceName)
    if ($result.ExitCode -ne 0 -and $result.ExitCode -ne 1062 -and $result.ExitCode -ne 1060) {
        throw ("sc.exe stop failed with exit code " + $result.ExitCode + ".")
    }

    if (-not (Wait-ServiceState 'STOPPED' 30)) {
        throw ("Service " + $script:ServiceName + " did not reach STOPPED within 30 seconds.")
    }
}

function Remove-ServiceIfPresent {
    if ((Get-ServiceState) -eq 'Absent') {
        Write-Host ("Service " + $script:ServiceName + " is not installed; nothing to delete.")
        return
    }

    Write-Safety `
        -Command ("sc.exe delete " + $script:ServiceName) `
        -Effect "Removes the service registration. The service must already be stopped." `
        -Reversible "yes - run install-service.ps1 again" `
        -Recovery ("sc.exe delete " + $script:ServiceName)

    $lastExit = -1
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $result = Invoke-Native 'sc.exe' @('delete', $script:ServiceName)
        $lastExit = $result.ExitCode
        if ($lastExit -eq 0 -or $lastExit -eq 1060) {
            break
        }

        Start-Sleep -Seconds 2
    }

    if ($lastExit -ne 0 -and $lastExit -ne 1060) {
        throw ("sc.exe delete failed with exit code " + $lastExit + ".")
    }

    if (-not (Wait-ServiceState 'Absent' 20)) {
        throw ("Service " + $script:ServiceName + " is still registered after delete.")
    }
}

function Set-DirectoryAcl {
    param([Parameter(Mandatory = $true)][string]$Path)

    New-Item -ItemType Directory -Path $Path -Force | Out-Null

    # SIDs instead of localized names: SYSTEM, Administrators, BUILTIN\Users.
    # Inheritance is removed first, then the three explicit ACEs are applied.
    $aclArgs = @(
        ('"' + $Path + '"'),
        '/inheritance:r',
        '/grant:r',
        '*S-1-5-18:(OI)(CI)F',
        '*S-1-5-32-544:(OI)(CI)F',
        '*S-1-5-32-545:(OI)(CI)RX'
    )

    $result = Invoke-Native 'icacls.exe' $aclArgs
    if ($result.ExitCode -ne 0) {
        throw ("icacls failed on " + $Path + " with exit code " + $result.ExitCode + ".")
    }
}

function Show-AclProof {
    param([Parameter(Mandatory = $true)][string]$Path)

    Write-Host ("icacls " + $Path)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & icacls.exe $Path 2>&1 | ForEach-Object { Write-Host ("  " + $_) }
    }
    finally {
        $ErrorActionPreference = $previous
    }
}

function Publish-Service {
    param([Parameter(Mandatory = $true)][string]$RepoRoot)

    $project = Join-Path $RepoRoot 'src\Service.Windows\Service.Windows.csproj'
    if (-not (Test-Path -LiteralPath $project)) {
        throw ("Service project not found: " + $project)
    }

    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -eq $dotnet) {
        throw ("dotnet SDK not found on PATH. Install the .NET 10 SDK and run this script again.")
    }

    $staging = Join-Path $env:TEMP ('DeviceControl-service-publish-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $staging -Force | Out-Null

    Write-Safety `
        -Command ("dotnet publish `"" + $project + "`" -c Release -o `"" + $staging + "`"") `
        -Effect "Builds the service in Release into a temporary staging folder. The repository bin folder is not installed." `
        -Reversible "yes - the staging folder is deleted after the copy" `
        -Recovery "nothing to recover; no service state changes in this step"

    $result = Invoke-Native 'dotnet' @(
        'publish', ('"' + $project + '"'), '-c', 'Release', '-o', ('"' + $staging + '"'), '--nologo', '-p:NuGetAudit=false'
    )
    if ($result.ExitCode -ne 0) {
        throw ("dotnet publish failed with exit code " + $result.ExitCode + ".")
    }

    $exe = Join-Path $staging $script:ServiceExeName
    $runtimeConfig = Join-Path $staging $script:RuntimeConfigName
    if (-not (Test-Path -LiteralPath $exe)) {
        throw ("Published output is missing " + $script:ServiceExeName + ".")
    }

    if (-not (Test-Path -LiteralPath $runtimeConfig)) {
        throw ("Published output is missing " + $script:RuntimeConfigName + ".")
    }

    return $staging
}

function Copy-ServiceFiles {
    param([Parameter(Mandatory = $true)][string]$Staging)

    New-Item -ItemType Directory -Path $script:InstallRoot -Force | Out-Null
    Copy-Item -Path (Join-Path $Staging '*') -Destination $script:InstallRoot -Recurse -Force

    $exe = Join-Path $script:InstallRoot $script:ServiceExeName
    $runtimeConfig = Join-Path $script:InstallRoot $script:RuntimeConfigName
    $serviceDll = Join-Path $script:InstallRoot 'DeviceControl.Service.Windows.dll'
    $depsJson = Join-Path $script:InstallRoot 'DeviceControl.Service.Windows.deps.json'
    if (-not (Test-Path -LiteralPath $exe)) {
        throw ("Installed output is missing " + $exe + ".")
    }

    $hasRuntimeConfig = Test-Path -LiteralPath $runtimeConfig
    $hasSelfContainedDeps = (Test-Path -LiteralPath $serviceDll) -and (Test-Path -LiteralPath $depsJson)
    if (-not $hasRuntimeConfig -and -not $hasSelfContainedDeps) {
        throw ("Installed output is missing " + $runtimeConfig + " (and self-contained .dll/.deps.json).")
    }

    return $exe
}

function Copy-InstallScripts {
    param([Parameter(Mandatory = $true)][string]$SourceDirectory)

    $resolvedSourceDir = [System.IO.Path]::GetFullPath($SourceDirectory).TrimEnd('\', '/')
    $resolvedDestDir = [System.IO.Path]::GetFullPath($script:InstallScriptsRoot).TrimEnd('\', '/')

    New-Item -ItemType Directory -Path $script:InstallScriptsRoot -Force | Out-Null

    $scriptNames = @(
        'install-service.ps1',
        'uninstall-service.ps1',
        'service-install-common.ps1'
    )

    foreach ($scriptName in $scriptNames) {
        $sourcePath = Join-Path $resolvedSourceDir $scriptName
        if (-not (Test-Path -LiteralPath $sourcePath)) {
            throw ("Required install script is missing: " + $sourcePath)
        }

        $destinationPath = Join-Path $resolvedDestDir $scriptName
        if ([string]::Equals($sourcePath, $destinationPath, [System.StringComparison]::OrdinalIgnoreCase)) {
            continue
        }

        Copy-Item -LiteralPath $sourcePath -Destination $destinationPath -Force
    }

    Set-DirectoryAcl -Path $script:InstallScriptsRoot
}

function Get-StateFilePresent {
    return (Test-Path -LiteralPath $script:StateFile)
}
