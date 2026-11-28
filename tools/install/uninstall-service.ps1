# uninstall-service.ps1 - stop, delete, and optionally remove data for the Device Control service.
#
# Run elevated, from 64-bit PowerShell:
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\install\uninstall-service.ps1
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\install\uninstall-service.ps1 -RemoveData
#
# Uninstall guard (TASKS.md, M2-1): if %ProgramData%\DeviceControl\state\state.json exists, this script refuses
# to stop or delete the service unless -Force is given. The state file may be the only
# record of a device this service disabled. The restore call itself lands in M2-5.
#
# Every mutating step prints Command / Effect / Reversible / Recovery before it runs.

[CmdletBinding()]
param(
    [switch]$Force,
    [switch]$RemoveData
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# $PSScriptRoot is empty when the file is not executed as a file; resolve the folder and
# fail with an actionable message instead of a Split-Path or dot-source binding error.
$scriptDirectory = $PSScriptRoot
if ([string]::IsNullOrEmpty($scriptDirectory) -and -not [string]::IsNullOrEmpty($PSCommandPath)) {
    $scriptDirectory = Split-Path -Parent $PSCommandPath
}

if ([string]::IsNullOrEmpty($scriptDirectory) -or
    -not (Test-Path -LiteralPath (Join-Path $scriptDirectory 'service-install-common.ps1'))) {
    Write-Host ''
    Write-Host ('ERROR: cannot locate this script''s folder. Run it as a file, not as pasted text: ' +
        'powershell -NoProfile -ExecutionPolicy Bypass -File tools\install\uninstall-service.ps1')
    exit 1
}

. (Join-Path $scriptDirectory 'service-install-common.ps1')

try {
    Assert-Administrator
    Assert-64BitProcess

    Write-Host ''
    Write-Host 'Device Control Service - uninstall'
    Write-Host ('Service name : ' + $script:ServiceName)
    Write-Host ('Binary       : ' + $script:ServiceExe)
    Write-Host ('Data root    : ' + $script:ProgramDataRoot)
    Write-Host ('State file   : ' + $script:StateFile)
    Write-Host ('Remove data  : ' + $RemoveData.IsPresent)
    Write-Host ('Force        : ' + $Force.IsPresent)

    # The state file is the restore record. Never delete the only copy by accident.
    if ((Get-StateFilePresent) -and -not $Force) {
        Write-Host ''
        Write-Host 'REFUSING: the state file exists and may record changed devices that must be restored.'
        Write-Host ('  ' + $script:StateFile)
        Write-Host 'Restore the recorded mechanisms first (wired in M2-5), then run this script again.'
        Write-Host 'If you accept the risk, re-run with -Force.'
        Write-Host 'Nothing has been changed.'
        exit 2
    }

    if ((Get-StateFilePresent) -and $Force) {
        Write-Host ''
        if ($RemoveData.IsPresent) {
            Write-Host 'WARNING: -Force and -RemoveData were given while the state file exists.'
            Write-Host ('  ' + $script:StateFile)
            Write-Host 'The restore record will be DELETED by -RemoveData. Any device this service changed'
            Write-Host 'and did not restore will stay changed. Restore it first if you are not certain.'
        }
        else {
            Write-Host 'WARNING: -Force was given while the state file exists. The restore record will be left in place.'
            Write-Host ('  ' + $script:StateFile)
        }
    }

    # 1. Stop.
    Write-Safety `
        -Command ("sc.exe stop " + $script:ServiceName + " (tolerates 1062 when already stopped)") `
        -Effect "Stops the service and releases its executable." `
        -Reversible ("yes - sc.exe start " + $script:ServiceName) `
        -Recovery ("sc.exe start " + $script:ServiceName)
    Stop-ServiceIfPresent

    # 2. Delete the registration.
    Write-Safety `
        -Command ("sc.exe delete " + $script:ServiceName) `
        -Effect "Removes the service registration; it will no longer start at boot." `
        -Reversible "yes - install-service.ps1 creates it again" `
        -Recovery ("sc.exe delete " + $script:ServiceName)
    Remove-ServiceIfPresent

    # 3. Remove the stable Program Files binaries.
    if (Test-Path -LiteralPath $script:InstallRoot) {
        Write-Safety `
            -Command ("Remove-Item -LiteralPath `"" + $script:InstallRoot + "`" -Recurse -Force") `
            -Effect "Deletes the installed service binaries from Program Files." `
            -Reversible "yes - install-service.ps1 publishes and copies them again" `
            -Recovery "re-run install-service.ps1"

        $removed = $false
        for ($attempt = 1; $attempt -le 5; $attempt++) {
            try {
                Remove-Item -LiteralPath $script:InstallRoot -Recurse -Force -ErrorAction Stop
                $removed = $true
                break
            }
            catch {
                Start-Sleep -Seconds 1
            }
        }

        if (-not $removed) {
            throw ("Could not remove " + $script:InstallRoot + "; a process may still hold the executable.")
        }
    }
    else {
        Write-Host ("Install folder is already absent: " + $script:InstallRoot)
    }

    # Release any working-directory handle held inside Program Files\DeviceControl before deleting folders.
    $currentLocation = [System.IO.Path]::GetFullPath((Get-Location).Path).TrimEnd('\', '/')
    $installParentFull = [System.IO.Path]::GetFullPath($script:InstallParent).TrimEnd('\', '/')
    if ($currentLocation.Equals($installParentFull, [System.StringComparison]::OrdinalIgnoreCase) -or
        $currentLocation.StartsWith($installParentFull + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        Set-Location -LiteralPath $env:SystemRoot
    }

    # 3a. Remove the staged admin-owned install scripts folder before checking the parent folder.
    if (Test-Path -LiteralPath $script:InstallScriptsRoot) {
        Write-Safety `
            -Command ("Remove-Item -LiteralPath `"" + $script:InstallScriptsRoot + "`" -Recurse -Force") `
            -Effect "Deletes the staged install/uninstall scripts from Program Files." `
            -Reversible "yes - install-service.ps1 stages them again" `
            -Recovery "re-run install-service.ps1"

        $scriptsRemoved = $false
        for ($attempt = 1; $attempt -le 5; $attempt++) {
            try {
                Remove-Item -LiteralPath $script:InstallScriptsRoot -Recurse -Force -ErrorAction Stop
                $scriptsRemoved = $true
                break
            }
            catch {
                Start-Sleep -Seconds 1
            }
        }

        if (-not $scriptsRemoved) {
            throw ("Could not remove " + $script:InstallScriptsRoot + "; a process may still hold a script file.")
        }
    }
    else {
        Write-Host ("Install scripts folder is already absent: " + $script:InstallScriptsRoot)
    }

    # 3b. Remove the parent folder the installer created, but only while it is empty.
    # Leaving an empty C:\Program Files\DeviceControl behind is a visible leftover of an
    # uninstall that claims to be complete. A non-empty folder is left alone (never recurse:
    # something else may have put files there).
    if (Test-Path -LiteralPath $script:InstallParent) {
        $parentEntries = @(Get-ChildItem -LiteralPath $script:InstallParent -Force -ErrorAction SilentlyContinue)
        if ($parentEntries.Count -eq 0) {
            Write-Safety `
                -Command ("Remove-Item -LiteralPath `"" + $script:InstallParent + "`"") `
                -Effect "Deletes the empty parent folder the installer created next to the service folder." `
                -Reversible "yes - install-service.ps1 recreates it" `
                -Recovery "re-run install-service.ps1"

            try {
                Remove-Item -LiteralPath $script:InstallParent -Force -ErrorAction Stop
            }
            catch {
                Write-Host ("Could not remove " + $script:InstallParent + "; leaving it in place: " + $_.Exception.Message)
            }
        }
        else {
            Write-Host ("Keeping " + $script:InstallParent + ": it is not empty.")
        }
    }

    # 4. Data: keep by default, remove only when asked.
    if ($RemoveData.IsPresent) {
        if (Test-Path -LiteralPath $script:ProgramDataRoot) {
            Write-Safety `
                -Command ("Remove-Item -LiteralPath `"" + $script:ProgramDataRoot + "`" -Recurse -Force") `
                -Effect "Deletes logs and the state file under ProgramData. This is the destructive option." `
                -Reversible "no - the logs and state are gone" `
                -Recovery "re-run install-service.ps1 to recreate empty folders; prior state cannot be recovered"
            Remove-Item -LiteralPath $script:ProgramDataRoot -Recurse -Force -ErrorAction Stop
        }
        else {
            Write-Host ("Data folder is already absent: " + $script:ProgramDataRoot)
        }
    }
    else {
        Write-Host ("Keeping data (default): " + $script:ProgramDataRoot)
        Write-Host 'Use -RemoveData to delete logs and the state file.'
    }

    # 5. Verify.
    $state = Get-ServiceState
    if ($state -ne 'Absent') {
        throw ("Service " + $script:ServiceName + " is still registered (state " + $state + ").")
    }

    if (Test-Path -LiteralPath $script:ServiceExe) {
        throw ("Service executable is still present: " + $script:ServiceExe)
    }

    if (Test-Path -LiteralPath $script:InstallRoot) {
        throw ("Service install folder is still present: " + $script:InstallRoot)
    }

    if (Test-Path -LiteralPath $script:InstallScriptsRoot) {
        throw ("Install scripts folder is still present: " + $script:InstallScriptsRoot)
    }

    if (Test-Path -LiteralPath $script:InstallParent) {
        $remainingEntries = @(Get-ChildItem -LiteralPath $script:InstallParent -Force -ErrorAction SilentlyContinue)
        if ($remainingEntries.Count -eq 0) {
            throw ("Install parent folder is still present and empty: " + $script:InstallParent)
        }

        Write-Host ("Keeping " + $script:InstallParent + " because other files remain.")
    }

    Write-Host ''
    Write-Host 'Uninstall complete.'
    Write-Host ('Service state  : ' + $state)
    Write-Host ('Install root   : ' + (Test-Path -LiteralPath $script:InstallRoot))
    Write-Host ('Install scripts: ' + (Test-Path -LiteralPath $script:InstallScriptsRoot))
    Write-Host ('Install parent : ' + (Test-Path -LiteralPath $script:InstallParent))
    Write-Host ('Data root      : ' + (Test-Path -LiteralPath $script:ProgramDataRoot))
    exit 0
}
catch {
    Write-Host ''
    Write-Host ('ERROR: ' + $_.Exception.Message)
    exit 1
}
