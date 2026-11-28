# Changelog

All notable changes to **Device Control** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.0] - 2026-11-28

First public `v1.0.0` release of **Device Control** — verified on a clean Windows 11 Pro 24H2 (build `26100.4349`) Hyper-V VM (Administrator & Standard User install, upgrade, clean uninstall, watchdog crash recovery, service stop/kill recovery, and hard-reset boot recovery), plus 392 Core unit tests and 813 Windows integration tests.

### Added

- **Core (`DeviceControl.Core`, `net10.0`, zero third-party NuGet dependencies):**
  - Schema v1 JSON configuration loader, normalizer, field-level validator, atomic writer, and backup recovery (`config/sample.json`).
  - Semantic action model and `ActionDispatcher` with per-`DeviceKey` serialization, parallel cross-family execution, 10 s default/IPC timeout, 15 s panic composite timeout, and 300 ms repeat guard.
  - Global hotkey parser supporting `Ctrl`/`Alt`/`Shift`/`Win` + key combos and `F13`–`F24`.
  - Frozen IPC v3 length-prefixed JSON framing, codec, and closed 6-operation allowlist (`status`, `heartbeat`, `restore`, `reset`, `record`, `action`).
  - Structured JSONL logging with file size rotation and 30-day startup retention (`LogRetention`).
  - Core Audio `CaptureEndpointMute` with 50 ms readback polling (up to 1 s, single retry at 250 ms) to handle Bluetooth hands-free lag.
- **User-Session Tray App (`DeviceControl.App.Windows`, `net10.0-windows10.0.19041.0`):**
  - Raw Input global hotkey listener (captures combos inside fullscreen games where `RegisterHotKey` fails) plus `RegisterHotKey` conflict detection and warning surfacing.
  - `Mic` L1 Core Audio endpoint mute across all active capture endpoints with a 2 s off-state guard on endpoint changes.
  - `Bluetooth` L1 WinRT `Windows.Devices.Radios` toggle (`off`/`on`/`toggle`) with readback verification and hardware/policy `Disabled`/`Unknown` protection.
  - `Panic All` (`panic.all`) and `Unpanic / Restore All` (`panic.restore`) orchestration across configured `settings.panic.includes` families.
  - User-session launch actions (`.exe` via direct `Process.Start` argument arrays, `.ps1` via pinned `System32\WindowsPowerShell\v1.0\powershell.exe` with visible console, and shell folders/documents; `.bat`/`.cmd` remain blocked) and `winmm.dll` `.wav` audio cue playback.
  - Single-instance tray host with CLI flags `--config <path>`, `--restore`, and `--shutdown`.
- **WinForms Settings UI (7 tabs, zero external UI packages):**
  - `Status`: verified live per-family state (`Unknown` / `Off` / `On` / `Partial`, never guesses `Off`), last operation details, and manual On/Off/Toggle/Panic/Restore controls.
  - `Shortcuts`: inline key-capture control, `HotkeyParser` validation, `RegisterHotKey` conflict warnings, action binding editor, and action preview.
  - `Panic`: `settings.panic.includes` family membership editor with connectivity-cut warning when `wifi` or `ethernet` is included.
  - `Hardware`: asynchronous, non-blocking read-only view of detected hardware per family (`auto` family-wide v1 targeting).
  - `Logs`: local JSONL log viewer/filter (`app` & `service`) and local-only `.zip` diagnostic bundle export (`manifest.json`, `app-logs/`, `service-logs/`, `config-sanitized.json`).
  - `Service & Setup`: `DeviceControlService` status inspection and elevated install/repair/uninstall launcher validating admin-owned scripts under `%ProgramFiles%\DeviceControl\install\`.
  - `Appearance`: `SystemDefault` / `Light` / `Dark` mode (including dark title bar) and customizable `%LocalAppData%\DeviceControl\theme.json`.
- **Recovery Service (`DeviceControl.Service.Windows`, `LocalSystem`, Session 0):**
  - Raw Win32 SCM service host (`DeviceControlService`) with console diagnostic mode.
  - Named-pipe IPC v3 server with inheritance-free interactive-user DACL, `PIPE_REJECT_REMOTE_CLIENTS`, `FILE_FLAG_FIRST_PIPE_INSTANCE`, bounded concurrency slots, caller PID/token SID/session verification, and client-side `TokenImpersonationLevel.Identification` + `SYSTEM`/`Administrators` server SID verification.
  - `Camera` L2 SetupAPI (`Camera` + `Image`/`usbvideo`) discovery, pinned `System32\pnputil.exe` disable/enable, and CfgMgr32 readback.
  - `WiFi` and `Ethernet` L2 physical-adapter disable/enable (SetupAPI/CfgMgr32 + IP Helper API `GetAdaptersAddresses`, link/route/DNS recovery verification, and sole-connection warning).
  - Atomic `state.json` v1 store with record-before-mutate invariant, empty-means-deleted cleanup, corrupt-file quarantine, and `RestorerRegistry` covering all 5 families (`mic`, `camera`, `bluetooth`, `wifi`, `ethernet`).
  - Automatic recovery on clean app exit, 60 s watchdog (10 s app heartbeat, 5 s poll, 30 s retry on transient failure), and 120 s boot-grace restoration after reboot/power loss.
- **Installer, Verification & Documentation:**
  - Self-contained `win-x64` release packager, installer, and uninstaller (`installer/build-release.ps1`, `installer/install.ps1`, `installer/uninstall.ps1`) preserving existing user `config.json` / `theme.json` on upgrade and enforcing the `state.json` uninstall guard.
  - Malformed IPC fuzz test suite (`tests/Integration.Windows/Fuzz/`) and disposable-VM crash/power-loss test harness (`tools/vm-harness/Invoke-VmCrashMatrix.ps1`).
  - Documentation suite: [README.md](README.md), [docs/release.md](docs/release.md) (unsigned `v1.0.0` decision & verification guide), [docs/trust-model.md](docs/trust-model.md), [docs/faq.md](docs/faq.md), and [GitHub bug report template](.github/ISSUE_TEMPLATE/bug_report.md).
