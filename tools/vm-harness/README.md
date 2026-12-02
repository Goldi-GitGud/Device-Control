# VM Crash & Power-Loss Matrix Harness (`M5-2b`)

> **WARNING — DISPOSABLE VM ONLY**
> `Invoke-VmCrashMatrix.ps1` force-kills `DeviceControl.App.Windows` and `DeviceControlService`, stops/restarts the Windows service, and verifies recovery state files.
> **NEVER** run this harness against a developer workstation or production host. It requires `-ConfirmDisposableVm` and refuses to run without it.

## Purpose

Automates the owner-run **Task M5-2b** crash, service-termination, and post-reboot recovery matrix inside a clean disposable Windows VM (see `TASKS.md` `M5-2b` and `PLAN.md` §8).

## Prerequisites (Inside the Disposable VM)

1. Windows 10 (build >= 19041) or Windows 11 clean VM.
2. `DeviceControlService` installed and running (`tools\install\install-service.ps1`), and `DeviceControl.App.Windows.exe` installed/running.
3. Open an **elevated 64-bit PowerShell** window (`Run as administrator` — required for `ServiceStop` and `ServiceKill`).
4. For `AppKill`, `ServiceStop`, and `PostRebootVerify` (before VM reset), trigger at least one active privacy cut (for example `mic.off` or `camera.off`) so `%ProgramData%\DeviceControl\state\state.json` is populated.

## Parameters

| Parameter | Required | Default | Description |
|---|---|---|---|
| `-ConfirmDisposableVm` | **Yes** | `false` | Safety switch confirming execution inside a disposable VM. Omitting it immediately exits non-zero. |
| `-Scenario` | **Yes** | — | One of `AppKill`, `ServiceStop`, `ServiceKill`, `PostRebootVerify`. |
| `-AppExe` | No | `$env:ProgramFiles\DeviceControl\app\DeviceControl.App.Windows.exe` | Path to the tray app executable. |
| `-StateFile` | No | `$env:ProgramData\DeviceControl\state\state.json` | Path to the service recovery state file. |
| `-ServiceLog` | No | `$env:ProgramData\DeviceControl\logs\service.log` | Path to the service JSONL log file. |
| `-StateWaitSeconds` | No | `30` | Seconds to wait for `state.json` to become populated when preparing `AppKill` or `ServiceStop`. |

## Scenarios & Usage

### 1. `AppKill` (Watchdog Crash Recovery, ~64 s)

Verifies `DeviceControlService` and `DeviceControl.App.Windows` are running, waits for populated `state.json`, force-kills the tray app (`Stop-Process -Force`), and polls up to **110 s** for the 60 s watchdog (+ 5 s poll) to restore recorded cuts and clear `state.json`.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\vm-harness\Invoke-VmCrashMatrix.ps1 -Scenario AppKill -ConfirmDisposableVm
```

### 2. `ServiceStop` (State Persistence Across Clean Stop)

Verifies `state.json` is populated, runs `sc.exe stop DeviceControlService`, confirms `state.json` remains intact while the service is `STOPPED`, restarts the service with `sc.exe start DeviceControlService`, and verifies recovery behavior and `service.log`.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\vm-harness\Invoke-VmCrashMatrix.ps1 -Scenario ServiceStop -ConfirmDisposableVm
```

### 3. `ServiceKill` (SCM Failure-Recovery Restart, ~5 s)

Reads the running `DeviceControlService` PID, terminates it with `taskkill /F /PID`, waits for SCM `restart/5000/10000/30000` recovery to bring the service back to `RUNNING` with a new PID, verifies zero `state.corrupt-*.json` quarantine files, and prints `service.log`.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\vm-harness\Invoke-VmCrashMatrix.ps1 -Scenario ServiceKill -ConfirmDisposableVm
```

### 4. `PostRebootVerify` (Hard Reset / Power-Loss Boot-Grace Recovery, ~120 s)

1. Inside the disposable VM, trigger a cut so `state.json` is populated.
2. Perform a **VM hard reset / power-off** (simulating sudden power loss).
3. Boot the VM back up (do **not** launch the tray app yet if testing unattended boot-grace restore) and run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\vm-harness\Invoke-VmCrashMatrix.ps1 -Scenario PostRebootVerify -ConfirmDisposableVm
```

Polls up to **160 s** for the 120 s boot-grace timer in `RecoveryCoordinator` to restore all recorded devices/mechanisms, clear `state.json`, and emit `recovery.restored` / `boot-grace-expired` lines in `service.log`.

## Output & Matrix Evidence

Every step logs `[INFO]`, `[PASS]`, or `[FAIL]` with timestamps, observed durations, and recent `service.log` proof lines so outcomes can be pasted directly into `docs/test-matrix.md` for `M5-2b`.
