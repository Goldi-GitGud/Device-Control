# uninstall.ps1 - uninstall Device Control (tray app, service, shortcut, and registry metadata).
#
# Run elevated, from 64-bit PowerShell:
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\uninstall.ps1
#
# Optional flags:
#   -Force            Force service uninstall even when state.json is present
#   -RemoveData       Remove %ProgramData%\DeviceControl (service logs and state.json)
#   -RemoveUserData   Remove %LocalAppData%\DeviceControl (user config.json, theme.json, app logs)
#
# Every mutating step prints Command / Effect / Reversible / Recovery before it runs.

[CmdletBinding()]
param(
    [switch]$Force,
    [switch]$RemoveData,
    [switch]$RemoveUserData
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$scriptDirectory = $PSScriptRoot
if ([string]::IsNullOrEmpty($scriptDirectory) -and -not [string]::IsNullOrEmpty($PSCommandPath)) {
    $scriptDirectory = Split-Path -Parent $PSCommandPath
}

$commonScriptPath = $null
$uninstallServiceScript = $null
if (-not [string]::IsNullOrEmpty($scriptDirectory)) {
    $sameDirCommon = Join-Path $scriptDirectory 'service-install-common.ps1'
    $subDirCommon = Join-Path (Join-Path $scriptDirectory 'install') 'service-install-common.ps1'
    if (Test-Path -LiteralPath $sameDirCommon -PathType Leaf) {
        $commonScriptPath = $sameDirCommon
        $uninstallServiceScript = Join-Path $scriptDirectory 'uninstall-service.ps1'
    }
    elseif (Test-Path -LiteralPath $subDirCommon -PathType Leaf) {
        $commonScriptPath = $subDirCommon
        $uninstallServiceScript = Join-Path (Join-Path $scriptDirectory 'install') 'uninstall-service.ps1'
    }
}

if ([string]::IsNullOrEmpty($commonScriptPath) -or -not (Test-Path -LiteralPath $commonScriptPath -PathType Leaf)) {
    Write-Host ''
    Write-Host ('ERROR: cannot locate service-install-common.ps1. Run this script as a file from the package root ' +
        'or %ProgramFiles%\DeviceControl\install\uninstall.ps1.')
    exit 1
}

. $commonScriptPath

function Remove-DirectoryWithRetry {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][string]$Label
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        return
    }

    $removed = $false
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        try {
            Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
            $removed = $true
            break
        }
        catch {
            Start-Sleep -Seconds 1
        }
    }

    if (-not $removed -and (Test-Path -LiteralPath $Path)) {
        throw ("Could not remove " + $Label + " (" + $Path + "); a process may still hold a handle.")
    }
}

try {
    Assert-Administrator
    Assert-64BitProcess

    if (-not (Test-Path -LiteralPath $uninstallServiceScript -PathType Leaf)) {
        throw ("Required service uninstall script not found: " + $uninstallServiceScript)
    }

    # Switch CWD out of %ProgramFiles%\DeviceControl so we do not hold a folder lock during deletion.
    $currentLocation = [System.IO.Path]::GetFullPath((Get-Location).Path).TrimEnd('\', '/')
    $installParentFull = [System.IO.Path]::GetFullPath($script:InstallParent).TrimEnd('\', '/')
    if ($currentLocation.Equals($installParentFull, [System.StringComparison]::OrdinalIgnoreCase) -or
        $currentLocation.StartsWith($installParentFull + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        Set-Location -LiteralPath $env:SystemRoot
    }

    $installedAppExe = Join-Path $script:AppInstallRoot 'DeviceControl.App.Windows.exe'

    Write-Host ''
    Write-Host 'Device Control - Uninstall'
    Write-Host ('App root        : ' + $script:AppInstallRoot)
    Write-Host ('Service root    : ' + $script:InstallRoot)
    Write-Host ('Scripts root    : ' + $script:InstallScriptsRoot)
    Write-Host ('Force           : ' + $Force.IsPresent)
    Write-Host ('RemoveData      : ' + $RemoveData.IsPresent)
    Write-Host ('RemoveUserData  : ' + $RemoveUserData.IsPresent)

    # 1. Gracefully shut down the installed tray app via --shutdown so devices restore cleanly first.
    $runningProcesses = @(Get-Process -Name 'DeviceControl.App.Windows' -ErrorAction SilentlyContinue)
    if ((Test-Path -LiteralPath $installedAppExe -PathType Leaf) -and $runningProcesses.Count -gt 0) {
        Write-Safety `
            -Command ("`"" + $installedAppExe + "`" --shutdown") `
            -Effect "Signals the running Device Control tray app to restore any active cuts and exit before uninstalling the service." `
            -Reversible "yes - re-launch the tray app if uninstall aborts" `
            -Recovery ("Start `"" + $installedAppExe + "`"")

        $shutdownResult = Invoke-Native ('"' + $installedAppExe + '"') @('--shutdown')
        Write-Host ('--shutdown exit code: ' + $shutdownResult.ExitCode)

        $deadline = (Get-Date).AddSeconds(15)
        while ((Get-Date) -lt $deadline) {
            $remaining = @(Get-Process -Name 'DeviceControl.App.Windows' -ErrorAction SilentlyContinue)
            if ($remaining.Count -eq 0) {
                break
            }
            Start-Sleep -Milliseconds 300
        }

        $stillRunning = @(Get-Process -Name 'DeviceControl.App.Windows' -ErrorAction SilentlyContinue)
        if ($stillRunning.Count -gt 0) {
            throw ('DeviceControl.App.Windows.exe did not exit within 15 seconds. Close it from the tray and re-run uninstall.ps1.')
        }
    }

    # 2. Uninstall the Windows service (preserving state.json exit code 2 guard unless -Force).
    $serviceArgs = @{}
    if ($Force.IsPresent) {
        $serviceArgs['Force'] = $true
    }
    if ($RemoveData.IsPresent) {
        $serviceArgs['RemoveData'] = $true
    }

    & $uninstallServiceScript @serviceArgs
    $serviceExitCode = $LASTEXITCODE
    if ($serviceExitCode -ne 0) {
        Write-Host ''
        Write-Host ("Service uninstall did not complete (exit code " + $serviceExitCode + "). Aborting full uninstall; application files were not removed.")
        exit $serviceExitCode
    }

    # 3. Remove All Users Start Menu shortcut if present.
    $startMenuPrograms = [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonPrograms)
    if ([string]::IsNullOrWhiteSpace($startMenuPrograms)) {
        $startMenuPrograms = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs'
    }
    $shortcutPath = Join-Path $startMenuPrograms 'Device Control.lnk'
    if (Test-Path -LiteralPath $shortcutPath) {
        Write-Safety `
            -Command ("Remove-Item -LiteralPath `"" + $shortcutPath + "`" -Force") `
            -Effect "Removes the Start Menu shortcut for Device Control." `
            -Reversible "yes - install.ps1 recreates it" `
            -Recovery "re-run install.ps1"
        Remove-Item -LiteralPath $shortcutPath -Force
    }

    # 4. Remove Add/Remove Programs metadata.
    $uninstallRegPath = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\DeviceControl'
    if (Test-Path -LiteralPath $uninstallRegPath) {
        Write-Safety `
            -Command ("Remove-Item -LiteralPath `"" + $uninstallRegPath + "`" -Recurse -Force") `
            -Effect "Removes Device Control from Windows Installed Apps / Add or Remove Programs." `
            -Reversible "yes - install.ps1 recreates it" `
            -Recovery "re-run install.ps1"
        Remove-Item -LiteralPath $uninstallRegPath -Recurse -Force
    }

    # 5. Remove HKCU Run autostart entry ONLY if owned by the installed app executable.
    $runSubKeyPath = 'Software\Microsoft\Windows\CurrentVersion\Run'
    $runValueName = 'DeviceControl'
    $runKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($runSubKeyPath, $true)
    try {
        if ($null -ne $runKey) {
            $storedRunValue = $runKey.GetValue(
                $runValueName,
                $null,
                [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)

            if ($null -ne $storedRunValue) {
                $quotedInstalledExe = '"' + $installedAppExe + '"'
                $isOwnedByInstalledApp = ($storedRunValue -is [string]) -and (
                    $storedRunValue.Equals($quotedInstalledExe, [System.StringComparison]::OrdinalIgnoreCase) -or
                    $storedRunValue.Equals($installedAppExe, [System.StringComparison]::OrdinalIgnoreCase) -or
                    $storedRunValue.StartsWith($quotedInstalledExe + ' --config ', [System.StringComparison]::OrdinalIgnoreCase)
                )

                if ($isOwnedByInstalledApp) {
                    Write-Safety `
                        -Command ("Delete HKCU:\" + $runSubKeyPath + "\" + $runValueName) `
                        -Effect "Removes the Device Control logon autostart entry owned by this installation." `
                        -Reversible "yes - install.ps1 -EnableAutostart or Settings UI recreates it" `
                        -Recovery "re-run install.ps1 -EnableAutostart"
                    $runKey.DeleteValue($runValueName, $false)
                }
                else {
                    Write-Host ("Leaving HKCU:\" + $runSubKeyPath + "\" + $runValueName + " untouched (not owned by " + $installedAppExe + ").")
                }
            }
        }
    }
    finally {
        if ($null -ne $runKey) {
            $runKey.Dispose()
        }
    }

    # 6. Remove %ProgramFiles%\DeviceControl\app\ and %ProgramFiles%\DeviceControl\install\ (retrying cleanly).
    if (Test-Path -LiteralPath $script:AppInstallRoot) {
        Write-Safety `
            -Command ("Remove-Item -LiteralPath `"" + $script:AppInstallRoot + "`" -Recurse -Force") `
            -Effect "Deletes the installed tray application binaries from Program Files." `
            -Reversible "yes - install.ps1 restores them" `
            -Recovery "re-run install.ps1"
        Remove-DirectoryWithRetry -Path $script:AppInstallRoot -Label 'application install directory'
    }

    if (Test-Path -LiteralPath $script:InstallScriptsRoot) {
        Write-Safety `
            -Command ("Remove-Item -LiteralPath `"" + $script:InstallScriptsRoot + "`" -Recurse -Force") `
            -Effect "Deletes remaining staged install scripts from Program Files." `
            -Reversible "yes - install.ps1 stages them again" `
            -Recovery "re-run install.ps1"
        Remove-DirectoryWithRetry -Path $script:InstallScriptsRoot -Label 'install scripts directory'
    }

    # 7. Remove %ProgramFiles%\DeviceControl\ if empty.
    if (Test-Path -LiteralPath $script:InstallParent) {
        $remainingEntries = @(Get-ChildItem -LiteralPath $script:InstallParent -Force -ErrorAction SilentlyContinue)
        if ($remainingEntries.Count -eq 0) {
            Write-Safety `
                -Command ("Remove-Item -LiteralPath `"" + $script:InstallParent + "`"") `
                -Effect "Removes the empty DeviceControl parent folder from Program Files." `
                -Reversible "yes - install.ps1 recreates it" `
                -Recovery "re-run install.ps1"
            Remove-Item -LiteralPath $script:InstallParent -Force
        }
        else {
            Write-Host ("Keeping " + $script:InstallParent + ": other files remain.")
        }
    }

    # 8. Preserve %LocalAppData%\DeviceControl\ unless -RemoveUserData is explicitly specified.
    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $userDataRoot = Join-Path $env:LOCALAPPDATA 'DeviceControl'
        if ($RemoveUserData.IsPresent) {
            if (Test-Path -LiteralPath $userDataRoot) {
                Write-Safety `
                    -Command ("Remove-Item -LiteralPath `"" + $userDataRoot + "`" -Recurse -Force") `
                    -Effect "Deletes user config.json, theme.json, and tray logs under %LocalAppData%\DeviceControl." `
                    -Reversible "no - user settings and tray logs are deleted" `
                    -Recovery "recreate config in Settings UI after reinstall"
                Remove-Item -LiteralPath $userDataRoot -Recurse -Force
            }
        }
        elseif (Test-Path -LiteralPath $userDataRoot) {
            Write-Host ("Keeping user configuration and logs (default): " + $userDataRoot)
            Write-Host 'Use -RemoveUserData to delete %LocalAppData%\DeviceControl.'
        }
    }

    Write-Host ''
    Write-Host 'Device Control uninstall complete.'
    exit 0
}
catch {
    Write-Host ''
    Write-Host ('ERROR: ' + $_.Exception.Message)
    exit 1
}
