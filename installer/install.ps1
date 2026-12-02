# install.ps1 - install or upgrade Device Control (tray app + Windows service).
#
# Run elevated, from 64-bit PowerShell:
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
#
# Optional flags:
#   -Version <semver>     Version string written to Add/Remove Programs metadata (default 1.0.0)
#   -EnableAutostart      Register HKCU\...\Run\DeviceControl (refuses to overwrite foreign entries)
#   -NoStartMenu          Skip creating the All Users Start Menu shortcut
#   -NoLaunch             Do not launch the tray app after install completes
#
# Every mutating step prints Command / Effect / Reversible / Recovery before it runs.

[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [switch]$EnableAutostart,
    [switch]$NoStartMenu,
    [switch]$NoLaunch
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$scriptDirectory = $PSScriptRoot
if ([string]::IsNullOrEmpty($scriptDirectory) -and -not [string]::IsNullOrEmpty($PSCommandPath)) {
    $scriptDirectory = Split-Path -Parent $PSCommandPath
}

$packageInstallDir = if (-not [string]::IsNullOrEmpty($scriptDirectory)) { Join-Path $scriptDirectory 'install' } else { '' }
$commonScriptPath = if (-not [string]::IsNullOrEmpty($packageInstallDir)) { Join-Path $packageInstallDir 'service-install-common.ps1' } else { '' }

if ([string]::IsNullOrEmpty($scriptDirectory) -or -not (Test-Path -LiteralPath $commonScriptPath -PathType Leaf)) {
    Write-Host ''
    Write-Host ('ERROR: cannot locate package install\service-install-common.ps1. Run this script as a file from the ' +
        'extracted package root: powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1')
    exit 1
}

. $commonScriptPath

function Test-AutostartEntryOwnedByApp {
    param([Parameter(Mandatory = $false)]$StoredValue)

    if ($null -eq $StoredValue) {
        return $true
    }

    if ($StoredValue -isnot [string]) {
        return $false
    }

    $trimmed = $StoredValue.Trim()
    if ([string]::IsNullOrWhiteSpace($trimmed)) {
        return $false
    }

    $candidateExe = $null
    if ($trimmed.StartsWith('"')) {
        $closingQuote = $trimmed.IndexOf('"', 1)
        if ($closingQuote -le 1) {
            return $false
        }
        $candidateExe = $trimmed.Substring(1, $closingQuote - 1)
    }
    else {
        $candidateExe = $trimmed
    }

    if ([string]::IsNullOrWhiteSpace($candidateExe)) {
        return $false
    }

    try {
        $fileName = [System.IO.Path]::GetFileName($candidateExe)
        return [string]::Equals($fileName, 'DeviceControl.App.Windows.exe', [System.StringComparison]::OrdinalIgnoreCase)
    }
    catch {
        return $false
    }
}

try {
    Assert-Administrator
    Assert-64BitProcess

    $packageAppDir = Join-Path $scriptDirectory 'app'
    $packageServiceDir = Join-Path $scriptDirectory 'service'
    $packageAppExe = Join-Path $packageAppDir 'DeviceControl.App.Windows.exe'
    $packageServiceExe = Join-Path $packageServiceDir $script:ServiceExeName
    $packageInstallServiceScript = Join-Path $packageInstallDir 'install-service.ps1'
    $packageUninstallServiceScript = Join-Path $packageInstallDir 'uninstall-service.ps1'
    $packageUninstallScript = Join-Path $scriptDirectory 'uninstall.ps1'

    foreach ($requiredPath in @(
        $packageAppExe,
        $packageServiceExe,
        $packageInstallServiceScript,
        $packageUninstallServiceScript,
        $packageUninstallScript
    )) {
        if (-not (Test-Path -LiteralPath $requiredPath -PathType Leaf)) {
            throw ("Package payload is incomplete; missing required file: " + $requiredPath)
        }
    }

    $installedAppExe = Join-Path $script:AppInstallRoot 'DeviceControl.App.Windows.exe'

    Write-Host ''
    Write-Host 'Device Control - Install / Upgrade'
    Write-Host ('Version        : ' + $Version)
    Write-Host ('App target     : ' + $script:AppInstallRoot)
    Write-Host ('Service target : ' + $script:InstallRoot)
    Write-Host ('Scripts root   : ' + $script:InstallScriptsRoot)
    Write-Host ('Data root      : ' + $script:ProgramDataRoot)

    # 1. Gracefully shut down any running tray app instance via --shutdown before replacing binaries.
    $runningProcesses = @(Get-Process -Name 'DeviceControl.App.Windows' -ErrorAction SilentlyContinue)
    if ($runningProcesses.Count -gt 0) {
        $shutdownBinary = if (Test-Path -LiteralPath $installedAppExe -PathType Leaf) { $installedAppExe } else { $packageAppExe }
        Write-Safety `
            -Command ("`"" + $shutdownBinary + "`" --shutdown") `
            -Effect "Asks the running Device Control tray app to restore any active cuts and exit cleanly before upgrade." `
            -Reversible "yes - the tray app can be started again after install" `
            -Recovery ("Start `"" + $installedAppExe + "`"")

        $shutdownResult = Invoke-Native ('"' + $shutdownBinary + '"') @('--shutdown')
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
            throw ('DeviceControl.App.Windows.exe did not exit within 15 seconds. Close the tray app and re-run install.ps1.')
        }
    }

    # 2. Preserve user config.json and theme.json in %LocalAppData%\DeviceControl on upgrade.
    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $userDataRoot = Join-Path $env:LOCALAPPDATA 'DeviceControl'
        $userConfigPath = Join-Path $userDataRoot 'config.json'
        $userThemePath = Join-Path $userDataRoot 'theme.json'
        if ((Test-Path -LiteralPath $userConfigPath) -or (Test-Path -LiteralPath $userThemePath)) {
            Write-Host ('Preserving existing user configuration under: ' + $userDataRoot)
        }
    }

    # 3. Install/upgrade app binaries into %ProgramFiles%\DeviceControl\app\ and enforce ACL.
    Write-Safety `
        -Command ("Copy-Item `"" + $packageAppDir + "\*`" `"" + $script:AppInstallRoot + "`" -Recurse -Force + icacls") `
        -Effect "Installs or upgrades the tray application binaries under Program Files with admin-only write ACLs." `
        -Reversible "yes - uninstall.ps1 removes the application folder" `
        -Recovery "re-run install.ps1"

    if (Test-Path -LiteralPath $script:AppInstallRoot) {
        Remove-Item -LiteralPath $script:AppInstallRoot -Recurse -Force
    }
    New-Item -ItemType Directory -Path $script:AppInstallRoot -Force | Out-Null
    Copy-Item -Path (Join-Path $packageAppDir '*') -Destination $script:AppInstallRoot -Recurse -Force

    if (-not (Test-Path -LiteralPath $installedAppExe -PathType Leaf)) {
        throw ("Installed application executable is missing: " + $installedAppExe)
    }

    Set-DirectoryAcl -Path $script:AppInstallRoot

    # 4. Install/upgrade the LocalSystem Windows service from the pre-published package directory.
    Write-Safety `
        -Command ("& `"" + $packageInstallServiceScript + "`" -ServiceSourceDir `"" + $packageServiceDir + "`"") `
        -Effect "Installs or updates DeviceControlService, stages service install scripts, and verifies STATE : 4 RUNNING." `
        -Reversible "yes - uninstall.ps1 removes the service" `
        -Recovery "re-run install.ps1"

    & $packageInstallServiceScript -ServiceSourceDir $packageServiceDir
    if ($LASTEXITCODE -ne 0) {
        throw ("install-service.ps1 failed with exit code " + $LASTEXITCODE + ".")
    }

    # 5. Stage uninstall.ps1 into %ProgramFiles%\DeviceControl\install\uninstall.ps1 and re-apply ACL.
    $stagedUninstallScript = Join-Path $script:InstallScriptsRoot 'uninstall.ps1'
    Write-Safety `
        -Command ("Copy-Item `"" + $packageUninstallScript + "`" `"" + $stagedUninstallScript + "`" + Set-DirectoryAcl") `
        -Effect "Stages uninstall.ps1 alongside the admin-owned service scripts for Add/Remove Programs." `
        -Reversible "yes - uninstall.ps1 removes the install scripts folder" `
        -Recovery "re-run install.ps1"

    $resolvedUninstallSrc = [System.IO.Path]::GetFullPath($packageUninstallScript)
    $resolvedUninstallDst = [System.IO.Path]::GetFullPath($stagedUninstallScript)
    if (-not [string]::Equals($resolvedUninstallSrc, $resolvedUninstallDst, [System.StringComparison]::OrdinalIgnoreCase)) {
        Copy-Item -LiteralPath $packageUninstallScript -Destination $stagedUninstallScript -Force
    }
    Set-DirectoryAcl -Path $script:InstallScriptsRoot

    # 6. Create All Users Start Menu shortcut unless -NoStartMenu.
    $shortcutPath = $null
    if (-not $NoStartMenu.IsPresent) {
        $startMenuPrograms = [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonPrograms)
        if ([string]::IsNullOrWhiteSpace($startMenuPrograms)) {
            $startMenuPrograms = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs'
        }
        $shortcutPath = Join-Path $startMenuPrograms 'Device Control.lnk'

        Write-Safety `
            -Command ("Create shortcut `"" + $shortcutPath + "`" -> `"" + $installedAppExe + "`"") `
            -Effect "Adds a Start Menu shortcut for Device Control for all users." `
            -Reversible "yes - uninstall.ps1 deletes the shortcut" `
            -Recovery ("Remove-Item -LiteralPath `"" + $shortcutPath + "`" -Force")

        New-Item -ItemType Directory -Path $startMenuPrograms -Force | Out-Null
        $wshShell = $null
        $shortcut = $null
        try {
            $wshShell = New-Object -ComObject WScript.Shell
            $shortcut = $wshShell.CreateShortcut($shortcutPath)
            $shortcut.TargetPath = $installedAppExe
            $shortcut.WorkingDirectory = $script:AppInstallRoot
            $shortcut.Description = 'Device Control'
            $shortcut.Save()
        }
        finally {
            if ($null -ne $shortcut) {
                [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($shortcut)
            }
            if ($null -ne $wshShell) {
                [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($wshShell)
            }
        }
    }

    # 7. Write Add/Remove Programs uninstall metadata.
    $uninstallRegPath = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\DeviceControl'
    $pinnedPowerShellExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $uninstallCommand = '"' + $pinnedPowerShellExe + '" -NoProfile -ExecutionPolicy Bypass -File "' + $stagedUninstallScript + '"'

    Write-Safety `
        -Command ("Set-ItemProperty `"" + $uninstallRegPath + "`" (DisplayName, DisplayVersion, UninstallString, ...)") `
        -Effect "Registers Device Control in Windows Installed Apps / Add or Remove Programs." `
        -Reversible "yes - uninstall.ps1 removes the Uninstall registry key" `
        -Recovery ("Remove-Item -LiteralPath `"" + $uninstallRegPath + "`" -Recurse -Force")

    New-Item -Path $uninstallRegPath -Force | Out-Null
    Set-ItemProperty -Path $uninstallRegPath -Name 'DisplayName' -Value 'Device Control' -Type String
    Set-ItemProperty -Path $uninstallRegPath -Name 'Publisher' -Value 'Device Control Contributors' -Type String
    Set-ItemProperty -Path $uninstallRegPath -Name 'DisplayVersion' -Value $Version -Type String
    Set-ItemProperty -Path $uninstallRegPath -Name 'InstallLocation' -Value $script:InstallParent -Type String
    Set-ItemProperty -Path $uninstallRegPath -Name 'DisplayIcon' -Value $installedAppExe -Type String
    Set-ItemProperty -Path $uninstallRegPath -Name 'UninstallString' -Value $uninstallCommand -Type String
    Set-ItemProperty -Path $uninstallRegPath -Name 'NoModify' -Value 1 -Type DWord
    Set-ItemProperty -Path $uninstallRegPath -Name 'NoRepair' -Value 1 -Type DWord

    # 8. Optionally enable HKCU Run autostart while respecting AutostartRegistration ownership rules.
    if ($EnableAutostart.IsPresent) {
        $runSubKeyPath = 'Software\Microsoft\Windows\CurrentVersion\Run'
        $runValueName = 'DeviceControl'
        $desiredRunCommand = '"' + $installedAppExe + '"'

        Write-Safety `
            -Command ("Set HKCU:\" + $runSubKeyPath + "\" + $runValueName + " = " + $desiredRunCommand) `
            -Effect "Enables automatic logon launch for the current user after verifying ownership of any existing entry." `
            -Reversible "yes - uninstall.ps1 or Settings UI removes the owned Run value" `
            -Recovery ("Remove-ItemProperty -Path `"HKCU:\" + $runSubKeyPath + "`" -Name `"" + $runValueName + "`"")

        $readKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($runSubKeyPath, $false)
        $existingRunValue = $null
        try {
            if ($null -ne $readKey) {
                $existingRunValue = $readKey.GetValue(
                    $runValueName,
                    $null,
                    [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            }
        }
        finally {
            if ($null -ne $readKey) {
                $readKey.Dispose()
            }
        }

        if (-not (Test-AutostartEntryOwnedByApp -StoredValue $existingRunValue)) {
            throw ("Refusing to overwrite unrelated HKCU Run value '" + $runValueName +
                "' because it does not point to DeviceControl.App.Windows.exe.")
        }

        $writeKey = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($runSubKeyPath, $true)
        if ($null -eq $writeKey) {
            throw ("Failed to open or create HKCU:\" + $runSubKeyPath + " for writing.")
        }
        try {
            $writeKey.SetValue($runValueName, $desiredRunCommand, [Microsoft.Win32.RegistryValueKind]::String)
        }
        finally {
            $writeKey.Dispose()
        }
    }

    $hasMotw = $null -ne (Get-Item -LiteralPath $installedAppExe -Stream 'Zone.Identifier' -ErrorAction SilentlyContinue)
    if ($hasMotw) {
        Write-Host ''
        Write-Host ("NOTE: '" + $installedAppExe + "' carries a browser Mark-of-the-Web (Zone.Identifier) stream, which can trigger a SmartScreen prompt or cancel on launch.")
        Write-Host ("      After verifying SHA256SUMS.txt, you can clear it with: Get-ChildItem `"" + $script:InstallParent + "`" -Recurse -File | Unblock-File")
    }

    # 9. Launch the installed tray app unless -NoLaunch.
    if (-not $NoLaunch.IsPresent) {
        $currentSessionId = [System.Diagnostics.Process]::GetCurrentProcess().SessionId
        $explorerProcs = @(Get-Process -Name 'explorer' -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $currentSessionId })
        $explorerExe = Join-Path $env:SystemRoot 'explorer.exe'
        $useExplorer = ($explorerProcs.Count -gt 0) -and (Test-Path -LiteralPath $explorerExe)

        if ($useExplorer) {
            $launchTarget = if ($null -ne $shortcutPath -and (Test-Path -LiteralPath $shortcutPath)) { $shortcutPath } else { $installedAppExe }
            Write-Safety `
                -Command ("Start-Process -FilePath `"" + $explorerExe + "`" -ArgumentList '`"" + $launchTarget + "`"'") `
                -Effect "Asks the desktop Explorer shell to launch the tray application as the signed-in user rather than elevated." `
                -Reversible "yes - close via tray menu or --shutdown" `
                -Recovery ("`"" + $installedAppExe + "`" --shutdown")
        }
        else {
            Write-Safety `
                -Command ("Start-Process -FilePath `"" + $installedAppExe + "`" -WorkingDirectory `"" + $script:AppInstallRoot + "`"") `
                -Effect "Starts the Device Control tray application." `
                -Reversible "yes - close via tray menu or --shutdown" `
                -Recovery ("`"" + $installedAppExe + "`" --shutdown")
        }

        try {
            if ($useExplorer) {
                Start-Process -FilePath $explorerExe -ArgumentList ('"' + $launchTarget + '"') | Out-Null
            }
            else {
                Start-Process -FilePath $installedAppExe -WorkingDirectory $script:AppInstallRoot | Out-Null
            }
        }
        catch {
            Write-Host ''
            Write-Host ('WARNING: Installation completed and DeviceControlService is RUNNING, but launching the tray app failed: ' + $_.Exception.Message)
            Write-Host ("         If SmartScreen/AV blocked the launch, verify SHA256SUMS.txt and run: Get-ChildItem `"" + $script:InstallParent + "`" -Recurse -File | Unblock-File")
            Write-Host '         Then launch Device Control from the Start Menu.'
        }
    }

    Write-Host ''
    Write-Host 'Device Control installation complete.'
    exit 0
}
catch {
    Write-Host ''
    Write-Host ('ERROR: ' + $_.Exception.Message)
    exit 1
}
