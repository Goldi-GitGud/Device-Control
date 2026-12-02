<#
.SYNOPSIS
    Disposable-VM crash, service-kill, and post-reboot recovery harness for M5-2b.

.DESCRIPTION
    Automates the four M5-2b crash/recovery scenarios inside a DISPOSABLE VM ONLY:
      - AppKill          : Hard-kills DeviceControl.App.Windows while state.json is populated and
                           verifies crash recovery clears state.json (sub-second via PID exit, or ~60 s watchdog fallback, up to 110 s).
      - ServiceStop      : Stops DeviceControlService while state.json is populated, verifies
                           state.json persists while stopped, restarts the service, and verifies
                           recovery behavior.
      - ServiceKill      : Force-kills the DeviceControlService PID via taskkill /F /PID, waits
                           for SCM failure-recovery restart, and verifies state.json & log health.
      - PostRebootVerify : Verifies DeviceControlService is RUNNING after a VM hard reset /
                           power-loss test, polls up to 160 s for 120 s boot-grace restore to
                           clear state.json, and prints service.log proof lines.

    SAFETY: Refuses to run unless -ConfirmDisposableVm is explicitly supplied. Never run this
    script on a developer workstation or production host.
#>

[CmdletBinding()]
param(
    [ValidateSet('AppKill', 'ServiceStop', 'ServiceKill', 'PostRebootVerify')]
    [string]$Scenario,

    [switch]$ConfirmDisposableVm,

    [string]$AppExe = "$env:ProgramFiles\DeviceControl\app\DeviceControl.App.Windows.exe",

    [string]$StateFile = "$env:ProgramData\DeviceControl\state\state.json",

    [string]$ServiceLog = "$env:ProgramData\DeviceControl\logs\service.log",

    [int]$StateWaitSeconds = 30
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:ServiceName = 'DeviceControlService'

function Write-Step {
    param(
        [Parameter(Mandatory = $true)]
        [ValidateSet('INFO', 'PASS', 'FAIL')]
        [string]$Level,

        [Parameter(Mandatory = $true)]
        [string]$Message
    )

    $stamp = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
    Write-Host ("[{0}] [{1}] {2}" -f $stamp, $Level, $Message)
}

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'This scenario requires an elevated (Administrator) 64-bit PowerShell session.'
    }
}

function Get-ServiceInfo {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = (& sc.exe queryex $script:ServiceName 2>&1 | Out-String)
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }

    if ($code -ne 0) {
        return [pscustomobject]@{
            Installed = $false
            State     = 'Absent'
            ProcessId = 0
            RawOutput = $output
        }
    }

    $state = 'Unknown'
    if ($output -match 'STATE\s*:\s*\d+\s+(\S+)') {
        $state = $Matches[1].ToUpperInvariant()
    }

    $servicePid = 0
    if ($output -match 'PID\s*:\s*(\d+)') {
        $servicePid = [int]$Matches[1]
    }

    return [pscustomobject]@{
        Installed = $true
        State     = $state
        ProcessId = $servicePid
        RawOutput = $output
    }
}

function Wait-ServiceState {
    param(
        [Parameter(Mandatory = $true)][string]$TargetState,
        [int]$TimeoutSeconds = 30
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $info = Get-ServiceInfo
        if ($info.State -eq $TargetState) {
            return $info
        }

        if (-not $info.Installed -and $TargetState -ne 'Absent') {
            return $info
        }

        Start-Sleep -Milliseconds 500
    }

    return (Get-ServiceInfo)
}

function Invoke-Sc {
    param(
        [Parameter(Mandatory = $true)][string[]]$Arguments
    )

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = (& sc.exe @Arguments 2>&1 | Out-String)
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }

    return [pscustomobject]@{
        ExitCode = $code
        Output   = $output.Trim()
    }
}

# Callers must wrap in @(...) under Set-StrictMode because PowerShell unwraps returned arrays.
function Get-AppProcess {
    param([Parameter(Mandatory = $true)][string]$ExecutablePath)

    $processName = [System.IO.Path]::GetFileNameWithoutExtension($ExecutablePath)
    if ([string]::IsNullOrWhiteSpace($processName)) {
        $processName = 'DeviceControl.App.Windows'
    }

    return @(Get-Process -Name $processName -ErrorAction SilentlyContinue)
}

function Test-StatePopulated {
    param([Parameter(Mandatory = $true)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return $false
    }

    $item = Get-Item -LiteralPath $Path -ErrorAction SilentlyContinue
    return ($null -ne $item -and $item.Length -gt 0)
}

function Wait-ForPopulatedState {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [int]$TimeoutSeconds = 30
    )

    if (Test-StatePopulated -Path $Path) {
        return $true
    }

    if ($TimeoutSeconds -le 0) {
        return $false
    }

    Write-Step 'INFO' ("Waiting up to {0}s for populated state file at '{1}' (trigger a cut in the VM if not yet active)..." -f $TimeoutSeconds, $Path)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if (Test-StatePopulated -Path $Path) {
            return $true
        }

        Start-Sleep -Seconds 1
    }

    return $false
}

function Wait-ForStateCleared {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][int]$TimeoutSeconds,
        [switch]$RequireServiceRunning
    )

    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)

    while ((Get-Date) -lt $deadline) {
        if ($RequireServiceRunning.IsPresent) {
            $svc = Get-ServiceInfo
            if ($svc.State -ne 'RUNNING') {
                return [pscustomobject]@{
                    Cleared        = $false
                    ElapsedSeconds = [Math]::Round($stopwatch.Elapsed.TotalSeconds, 2)
                    FailureReason  = ("Service transitioned to '{0}' while waiting for restore." -f $svc.State)
                }
            }
        }

        if (-not (Test-Path -LiteralPath $Path)) {
            $stopwatch.Stop()
            return [pscustomobject]@{
                Cleared        = $true
                ElapsedSeconds = [Math]::Round($stopwatch.Elapsed.TotalSeconds, 2)
                FailureReason  = $null
            }
        }

        Start-Sleep -Seconds 1
    }

    $stopwatch.Stop()
    return [pscustomobject]@{
        Cleared        = $false
        ElapsedSeconds = [Math]::Round($stopwatch.Elapsed.TotalSeconds, 2)
        FailureReason  = ("State file still exists after {0}s: {1}" -f $TimeoutSeconds, $Path)
    }
}

# Callers must wrap in @(...) under Set-StrictMode because PowerShell unwraps returned arrays.
function Get-CorruptStateFiles {
    param([Parameter(Mandatory = $true)][string]$Path)

    $stateDir = Split-Path -Parent $Path
    if ([string]::IsNullOrWhiteSpace($stateDir) -or -not (Test-Path -LiteralPath $stateDir)) {
        return @()
    }

    return @(Get-ChildItem -LiteralPath $stateDir -Filter 'state.corrupt-*.json' -File -ErrorAction SilentlyContinue)
}

function Show-ServiceLogTail {
    param(
        [Parameter(Mandatory = $true)][string]$LogPath,
        [int]$TailLines = 25,
        [switch]$FilterRecoveryProof
    )

    if (-not (Test-Path -LiteralPath $LogPath)) {
        Write-Step 'INFO' ("Service log not found at '{0}'." -f $LogPath)
        return
    }

    Write-Step 'INFO' ("Reading recent entries from '{0}':" -f $LogPath)
    $lines = @(Get-Content -LiteralPath $LogPath -Tail 200 -ErrorAction SilentlyContinue)
    if ($FilterRecoveryProof.IsPresent) {
        $proofLines = @($lines | Where-Object { $_ -match 'recovery\.|service\.' })
        if ($proofLines.Count -gt 0) {
            $lines = @($proofLines | Select-Object -Last $TailLines)
        }
        else {
            $lines = @($lines | Select-Object -Last $TailLines)
        }
    }
    else {
        $lines = @($lines | Select-Object -Last $TailLines)
    }

    if ($lines.Count -eq 0) {
        Write-Step 'INFO' '(service.log is empty)'
        return
    }

    foreach ($line in $lines) {
        Write-Host ("  | {0}" -f $line)
    }
}

function Invoke-AppKillScenario {
    Write-Step 'INFO' 'Starting scenario: AppKill (PID-exit / watchdog crash-restore test)'

    $service = Get-ServiceInfo
    if (-not $service.Installed -or $service.State -ne 'RUNNING') {
        throw ("Prerequisite failed: service '{0}' is '{1}' (expected RUNNING)." -f $script:ServiceName, $service.State)
    }
    Write-Step 'PASS' ("Service '{0}' is RUNNING (PID {1})." -f $script:ServiceName, $service.ProcessId)

    $appProcs = @(Get-AppProcess -ExecutablePath $AppExe)
    if ($appProcs.Count -eq 0) {
        $existsNote = if (Test-Path -LiteralPath $AppExe) { "binary present at '$AppExe'" } else { "binary not found at '$AppExe'" }
        throw ("Prerequisite failed: tray app process is not running ({0}). Launch '{1}', trigger a privacy cut, and re-run." -f $existsNote, $AppExe)
    }
    $pidsText = ($appProcs | ForEach-Object { $_.Id }) -join ', '
    Write-Step 'PASS' ("Tray app is running (PID(s): {0})." -f $pidsText)

    if (-not (Wait-ForPopulatedState -Path $StateFile -TimeoutSeconds $StateWaitSeconds)) {
        throw ("Prerequisite failed: '{0}' is missing or empty after waiting {1}s. Trigger a privacy cut before AppKill." -f $StateFile, $StateWaitSeconds)
    }
    Write-Step 'PASS' ("Populated state file confirmed at '{0}'." -f $StateFile)

    foreach ($proc in $appProcs) {
        Write-Step 'INFO' ("Force-killing tray app PID {0} ({1})..." -f $proc.Id, $proc.ProcessName)
        Stop-Process -Id $proc.Id -Force -ErrorAction Stop
    }

    Start-Sleep -Seconds 1
    $remaining = @(Get-AppProcess -ExecutablePath $AppExe)
    if ($remaining.Count -gt 0) {
        throw 'Tray app process is still running after Stop-Process -Force.'
    }
    Write-Step 'PASS' 'Tray app terminated cleanly via Stop-Process -Force.'

    Write-Step 'INFO' 'Polling up to 110s for PID-exit (sub-second) or watchdog (~60s) restore to clear state.json...'
    $waitResult = Wait-ForStateCleared -Path $StateFile -TimeoutSeconds 110 -RequireServiceRunning
    Show-ServiceLogTail -LogPath $ServiceLog -TailLines 20 -FilterRecoveryProof

    if (-not $waitResult.Cleared) {
        throw ("Crash recovery did not clear state.json within 110s ({0})." -f $waitResult.FailureReason)
    }

    $corrupt = @(Get-CorruptStateFiles -Path $StateFile)
    if ($corrupt.Count -gt 0) {
        throw ("Unexpected quarantined state file(s) found: {0}" -f (($corrupt | ForEach-Object { $_.Name }) -join ', '))
    }

    Write-Step 'PASS' ("AppKill complete: state.json cleared by crash recovery in {0}s." -f $waitResult.ElapsedSeconds)
}

function Invoke-ServiceStopScenario {
    Assert-Administrator
    Write-Step 'INFO' 'Starting scenario: ServiceStop (state persistence across stop + restart recovery)'

    $service = Get-ServiceInfo
    if (-not $service.Installed -or $service.State -ne 'RUNNING') {
        throw ("Prerequisite failed: service '{0}' is '{1}' (expected RUNNING)." -f $script:ServiceName, $service.State)
    }
    Write-Step 'PASS' ("Service '{0}' is RUNNING (PID {1})." -f $script:ServiceName, $service.ProcessId)

    if (-not (Wait-ForPopulatedState -Path $StateFile -TimeoutSeconds $StateWaitSeconds)) {
        throw ("Prerequisite failed: '{0}' is missing or empty. Trigger a privacy cut before ServiceStop." -f $StateFile)
    }
    $stateBefore = (Get-Item -LiteralPath $StateFile).Length
    Write-Step 'PASS' ("Populated state file confirmed ({0} bytes) at '{1}'." -f $stateBefore, $StateFile)

    Write-Step 'INFO' ("Stopping '{0}' via sc.exe stop..." -f $script:ServiceName)
    $stopResult = Invoke-Sc -Arguments @('stop', $script:ServiceName)
    if ($stopResult.ExitCode -ne 0) {
        throw ("sc.exe stop failed (exit {0}): {1}" -f $stopResult.ExitCode, $stopResult.Output)
    }

    $stoppedInfo = Wait-ServiceState -TargetState 'STOPPED' -TimeoutSeconds 30
    if ($stoppedInfo.State -ne 'STOPPED') {
        throw ("Service did not reach STOPPED within 30s (current state: {0})." -f $stoppedInfo.State)
    }
    Write-Step 'PASS' ("Service '{0}' reached STOPPED." -f $script:ServiceName)

    if (-not (Test-StatePopulated -Path $StateFile)) {
        throw ("state.json did not persist while service was stopped: '{0}' is missing or empty." -f $StateFile)
    }
    Write-Step 'PASS' ("Verified state.json persisted while service was STOPPED ({0} bytes)." -f (Get-Item -LiteralPath $StateFile).Length)

    Write-Step 'INFO' ("Starting '{0}' via sc.exe start..." -f $script:ServiceName)
    $startResult = Invoke-Sc -Arguments @('start', $script:ServiceName)
    if ($startResult.ExitCode -ne 0 -and $startResult.ExitCode -ne 1056) {
        throw ("sc.exe start failed (exit {0}): {1}" -f $startResult.ExitCode, $startResult.Output)
    }

    $runningInfo = Wait-ServiceState -TargetState 'RUNNING' -TimeoutSeconds 30
    if ($runningInfo.State -ne 'RUNNING') {
        throw ("Service did not reach RUNNING within 30s (current state: {0})." -f $runningInfo.State)
    }
    Write-Step 'PASS' ("Service '{0}' restarted and reached RUNNING (PID {1})." -f $script:ServiceName, $runningInfo.ProcessId)

    $appProcs = @(Get-AppProcess -ExecutablePath $AppExe)
    if ($appProcs.Count -eq 0) {
        Write-Step 'INFO' 'Tray app is not running; polling up to 160s for 120s boot-grace recovery to clear state.json...'
        $waitResult = Wait-ForStateCleared -Path $StateFile -TimeoutSeconds 160 -RequireServiceRunning
        Show-ServiceLogTail -LogPath $ServiceLog -TailLines 20 -FilterRecoveryProof
        if (-not $waitResult.Cleared) {
            throw ("Boot-grace recovery after ServiceStop did not clear state.json within 160s ({0})." -f $waitResult.FailureReason)
        }
        Write-Step 'PASS' ("ServiceStop complete: state.json persisted while stopped and was cleared in {0}s after restart." -f $waitResult.ElapsedSeconds)
    }
    else {
        Start-Sleep -Seconds 3
        $stateStillPresent = Test-Path -LiteralPath $StateFile
        Show-ServiceLogTail -LogPath $ServiceLog -TailLines 20 -FilterRecoveryProof
        Write-Step 'INFO' ("Tray app is still running (PID(s): {0}); active session retains ownership while heartbeating (state.json present={1})." -f (($appProcs | ForEach-Object { $_.Id }) -join ', '), $stateStillPresent)
        Write-Step 'PASS' 'ServiceStop complete: state.json persisted across stop and service restarted cleanly.'
    }
}

function Invoke-ServiceKillScenario {
    Assert-Administrator
    Write-Step 'INFO' 'Starting scenario: ServiceKill (SCM failure-recovery restart test)'

    $service = Get-ServiceInfo
    if (-not $service.Installed -or $service.State -ne 'RUNNING' -or $service.ProcessId -le 0) {
        throw ("Prerequisite failed: service '{0}' is '{1}' with PID {2}." -f $script:ServiceName, $service.State, $service.ProcessId)
    }

    $originalPid = $service.ProcessId
    $hadStateBefore = Test-StatePopulated -Path $StateFile
    Write-Step 'PASS' ("Service '{0}' is RUNNING (PID {1}); state.json populated={2}." -f $script:ServiceName, $originalPid, $hadStateBefore)

    $taskkillExe = Join-Path $env:SystemRoot 'System32\taskkill.exe'
    Write-Step 'INFO' ("Force-killing service PID {0} via '{1} /F /PID {0}'..." -f $originalPid, $taskkillExe)

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $killOutput = (& $taskkillExe /F /PID $originalPid 2>&1 | Out-String).Trim()
        $killExit = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }

    if ($killExit -ne 0) {
        throw ("taskkill /F /PID {0} failed (exit {1}): {2}" -f $originalPid, $killExit, $killOutput)
    }
    Write-Step 'PASS' ("Killed service PID {0}: {1}" -f $originalPid, $killOutput)

    Write-Step 'INFO' 'Waiting up to 30s for SCM failure-recovery restart (expected ~5s)...'
    $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()
    $restartedInfo = $null
    $deadline = (Get-Date).AddSeconds(30)
    while ((Get-Date) -lt $deadline) {
        $current = Get-ServiceInfo
        if ($current.State -eq 'RUNNING' -and $current.ProcessId -gt 0 -and $current.ProcessId -ne $originalPid) {
            $restartedInfo = $current
            break
        }

        Start-Sleep -Milliseconds 500
    }
    $stopwatch.Stop()

    if ($null -eq $restartedInfo) {
        Show-ServiceLogTail -LogPath $ServiceLog -TailLines 20 -FilterRecoveryProof
        throw 'Service did not restart with a new PID via SCM recovery within 30s.'
    }

    $restartSeconds = [Math]::Round($stopwatch.Elapsed.TotalSeconds, 2)
    Write-Step 'PASS' ("SCM restarted '{0}' in {1}s with new PID {2}." -f $script:ServiceName, $restartSeconds, $restartedInfo.ProcessId)

    $corrupt = @(Get-CorruptStateFiles -Path $StateFile)
    if ($corrupt.Count -gt 0) {
        throw ("State file corruption detected after service kill: {0}" -f (($corrupt | ForEach-Object { $_.Name }) -join ', '))
    }

    $appProcs = @(Get-AppProcess -ExecutablePath $AppExe)
    if ($hadStateBefore -and $appProcs.Count -eq 0) {
        Write-Step 'INFO' 'State was populated and tray app is absent; polling up to 160s for 120s boot-grace recovery...'
        $waitResult = Wait-ForStateCleared -Path $StateFile -TimeoutSeconds 160 -RequireServiceRunning
        Show-ServiceLogTail -LogPath $ServiceLog -TailLines 20 -FilterRecoveryProof
        if (-not $waitResult.Cleared) {
            throw ("Recovery did not clear state.json after ServiceKill within 160s ({0})." -f $waitResult.FailureReason)
        }
        Write-Step 'PASS' ("ServiceKill complete: SCM restarted in {0}s and boot-grace cleared state.json in {1}s." -f $restartSeconds, $waitResult.ElapsedSeconds)
    }
    else {
        Start-Sleep -Seconds 2
        $statePresentNow = Test-Path -LiteralPath $StateFile
        Show-ServiceLogTail -LogPath $ServiceLog -TailLines 20 -FilterRecoveryProof
        Write-Step 'INFO' ("State file present after restart: {0} (corrupt quarantine files: 0)." -f $statePresentNow)
        Write-Step 'PASS' ("ServiceKill complete: SCM restarted service (PID {0} -> {1}) in {2}s." -f $originalPid, $restartedInfo.ProcessId, $restartSeconds)
    }
}

function Invoke-PostRebootVerifyScenario {
    Write-Step 'INFO' 'Starting scenario: PostRebootVerify (post-reboot / power-loss 120s boot-grace verification)'

    $service = Wait-ServiceState -TargetState 'RUNNING' -TimeoutSeconds 30
    if (-not $service.Installed -or $service.State -ne 'RUNNING') {
        throw ("Prerequisite failed: service '{0}' is '{1}' after reboot (expected RUNNING)." -f $script:ServiceName, $service.State)
    }
    Write-Step 'PASS' ("Service '{0}' is RUNNING (PID {1})." -f $script:ServiceName, $service.ProcessId)

    $corrupt = @(Get-CorruptStateFiles -Path $StateFile)
    if ($corrupt.Count -gt 0) {
        Write-Step 'INFO' ("Found quarantined corrupt state file(s): {0}" -f (($corrupt | ForEach-Object { $_.Name }) -join ', '))
    }

    if (-not (Test-Path -LiteralPath $StateFile)) {
        Write-Step 'INFO' ("state.json is already absent at '{0}'; checking service.log for boot-grace recovery proof." -f $StateFile)
        Show-ServiceLogTail -LogPath $ServiceLog -TailLines 25 -FilterRecoveryProof
        Write-Step 'PASS' 'PostRebootVerify complete: service is RUNNING and state.json is clear.'
        return
    }

    Write-Step 'INFO' ("state.json is present at '{0}'; polling up to 160s for 120s boot-grace recovery to clear it..." -f $StateFile)
    $waitResult = Wait-ForStateCleared -Path $StateFile -TimeoutSeconds 160 -RequireServiceRunning
    Show-ServiceLogTail -LogPath $ServiceLog -TailLines 25 -FilterRecoveryProof

    if (-not $waitResult.Cleared) {
        throw ("Boot-grace recovery did not clear state.json within 160s ({0})." -f $waitResult.FailureReason)
    }

    Write-Step 'PASS' ("PostRebootVerify complete: boot-grace recovery cleared state.json in {0}s." -f $waitResult.ElapsedSeconds)
}

try {
    if (-not $ConfirmDisposableVm.IsPresent) {
        throw 'Refusing to run without -ConfirmDisposableVm. This script force-kills processes/services and MUST ONLY run inside a disposable VM.'
    }

    if ([string]::IsNullOrWhiteSpace($Scenario)) {
        throw 'Missing -Scenario. Specify one of: AppKill, ServiceStop, ServiceKill, PostRebootVerify.'
    }

    if (-not [Environment]::Is64BitProcess) {
        throw 'Run this script from 64-bit PowerShell so %ProgramFiles% resolves to the native 64-bit Program Files directory.'
    }

    Write-Step 'INFO' ("Disposable VM confirmed. Scenario={0}" -f $Scenario)
    Write-Step 'INFO' ("Paths: AppExe='{0}', StateFile='{1}', ServiceLog='{2}'" -f $AppExe, $StateFile, $ServiceLog)

    switch ($Scenario) {
        'AppKill' { Invoke-AppKillScenario }
        'ServiceStop' { Invoke-ServiceStopScenario }
        'ServiceKill' { Invoke-ServiceKillScenario }
        'PostRebootVerify' { Invoke-PostRebootVerifyScenario }
        default { throw ("Unsupported scenario: {0}" -f $Scenario) }
    }

    exit 0
}
catch {
    Write-Step 'FAIL' $_.Exception.Message
    exit 1
}
