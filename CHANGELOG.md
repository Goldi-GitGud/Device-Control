# Changelog

All notable changes to **Device Control** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- **Virtual Camera Kill** (`vcam.off`, `vcam.on`, `vcam.toggle` & Lockdown Profile `VirtualCamera` target): stops/starts OBS Virtual Camera over local loopback OBS WebSocket v5 (`GetVirtualCamStatus`, `StopVirtualCam`, `StartVirtualCam` with readback verification and clean-exit/restore recovery) and disables/enables PnP virtual camera drivers (such as DroidCam, ManyCam, Iriun, NVIDIA Broadcast, Camo, Snap Camera, XSplit VCam, and `SWD\`/`ROOT\` software camera nodes via `VirtualCameraMatcher` and `DeviceControlService`) without turning off physical webcams.
- **Extra Input Triggers (Mouse Side Buttons, XInput Gamepad, WinMM MIDI)**: bind global triggers using mouse buttons (`MouseX1`, `MouseX2`, `MouseMiddle`, standalone or with keyboard modifiers via Raw Input), XInput controllers (`GamepadA`–`GamepadRight` and 2-button chords `GamepadLBRB`, `GamepadBackStart`, `GamepadL3R3` via `xinput1_4.dll`/`xinput9_1_0.dll`), or MIDI controllers (`MidiNote0`–`MidiNote127` and `MidiCC0`–`MidiCC127` via `winmm.dll`), with live recording support in `HotkeyCaptureBox` and lazy listener activation only when matching triggers are configured.
- **Named Lockdown Profiles** (`profiles[]` in `config.json`, `profile.<slug>`): create custom multi-target privacy profiles combining any subset of **Mic**, **Camera**, **Bluetooth**, **WiFi**, **Ethernet**, **Privacy Curtain**, and **OBS Privacy Scene** in `Settings → Lockdown` (including a one-click **Meeting Privacy** preset), bind them to global hotkeys in `Settings → Shortcuts`, and launch them directly from `Tray → Profiles` (`CompositeActionExecutor` shared with `PanicActionHandler`).
- **Portable / Service-Less Mode** (`--portable` CLI flag or `portable.flag` beside `DeviceControl.App.Windows.exe`): stores `config.json`, `theme.json`, `obs.json`, and `logs\` in `<exe-dir>\data\`, skips HKCU logon autostart writes, runs all user-session features locally (mic, Bluetooth, Privacy Curtain, OBS Privacy Scene, audio cues, launches, local profiles) with local restoration on **End Lockdown / Restore All** and clean exit, fails `camera.*`/`wifi.*`/`ethernet.*` cleanly via `PortableServiceRequiredHandler` explaining the Windows service requirement, and surfaces portable notices in the tray menu/tooltip, `Status`, and `Service & Setup`.
- Lightweight local **OBS WebSocket v5 Privacy Scene** actions (`obs.privacy.off`, `obs.privacy.on`, `obs.privacy.toggle`) using built-in `ClientWebSocket` + SHA-256 authentication, loopback-only validation, DPAPI-encrypted password storage in `%LocalAppData%\DeviceControl\obs.json`, and an `OBS Scene...` configuration dialog (`ObsSettingsDialog`) with live connection testing under `Settings → Appearance`.
- Expanded audio cue playback (`audio.*`) to support `.mp3`, `.m4a`, `.aac`, `.wma`, and `.flac` via built-in Windows `MediaPlayer` alongside the `.wav` `winmm` fast path (`HybridAudioPlayer`), sharing a single player across config reloads so cues never overlap.
- Custom multi-size **DC Shield** logo (`DeviceControl.ico` / `DeviceControlCut.ico`) across the tray, executable, Settings window, and Installed Apps entry, dynamically switching from **teal** (idle) to **red** whenever any cut or Privacy Curtain is active.
- Added distinct Numpad hotkey support (`Num0`–`Num9`, `NumAdd`, `NumSubtract`, `NumMultiply`, `NumDivide`, `NumDecimal`, plus `Numpad*` input aliases) separate from top-row digits, plus clearer modifier typo hints in hotkey validation (`Control` -> `Ctrl`, `Windows`/`Meta` -> `Win`, `Option` -> `Alt`).
- Instant **Fullscreen Privacy Curtain** (`screen.off`, `screen.on`, `screen.toggle`) covering all monitors (or primary monitor only) for screen-sharing protection via hotkey (opt-in — excluded from **Lockdown** by default), with custom `.png`/`.jpg`/`.bmp`/animated `.gif` background + scale modes (`Fit`, `Stretch`, `Center`) in `Settings → Appearance` (`theme.json`), solid near-black default & fallback, and a capture-excluded (`WDA_EXCLUDEFROMCAPTURE`) user-only double-click restore pill.
- Renamed user-facing **Panic** / **Unpanic** labels, tray items, notifications, and settings tab titles to **Lockdown** / **End Lockdown / Restore All** (while preserving `panic.all`, `panic.restore`, and `settings.panic.includes` in v1 `config.json` for backward compatibility).
- Sub-second client process-exit crash recovery (`WindowsClientProcessWatcher` + `RecoveryCoordinator`), racing OS process-handle exit notifications against the 60 s heartbeat watchdog fallback.

### Changed
- Grouped built-in device, Privacy Curtain, Virtual Camera, and OBS Privacy Scene actions in `Settings → Shortcuts` behind a compact **Action** + **Mode** (`Toggle` / `Off` / `On`) selector while preserving exact v1 canonical `config.json` action IDs (disabled automatically for **Lockdown All**, **End Lockdown / Restore All**, profiles, and custom actions).
- Extracted shared configuration field validation rules into `ConfigValidationRules` (used by both `ConfigValidator` and `ShortcutsValidation`) and split `ShortcutsPage` into focused partial files (`Layout`, `Triggers`, `CustomActions`, `Conflicts`, `Preview`).

### Fixed
- Styled inline warnings (recording hints, unsupported right-click hint, duplicate shortcut action warnings) in amber (`WarningSemanticColor` / `WarningText`) and validation/conflict/preview errors in red (`ErrorSemanticColor` / `ErrorText`) across System, Light, Dark, and Custom themes instead of plain body text.
- Eliminated false WiFi/Ethernet restore failure reports when `pnputil.exe` exceeds its process timeout (`NetworkAdapterController.CommandTimeout` raised to `12 s`, `CameraDeviceController` and `NetworkAdapterController` now run OS state readback whenever `pnputil` started, `NetworkDeviceActionHandler`/`NetworkDeviceRestorer`/`CameraDeviceActionHandler`/`CameraDeviceRestorer` succeed and clear `state.json` when readback confirms the target state or report `"timed out"` otherwise, and WiFi/Ethernet timeouts nest cleanly across IPC/dispatcher: `25 s` service / `26 s` dispatcher / `28 s` IPC client).
- Fixed mouse trigger recording (`MouseX1`, `MouseX2`, `MouseMiddle`) in `HotkeyCaptureBox` via a capture-scoped WinForms `IMessageFilter` that intercepts clicks anywhere in Settings (including over the `Record` button) and swallows trailing button-up / `WM_APPCOMMAND` navigation messages, and synchronized `RawInputHotkeyProvider` raw-mouse device registration across thread startup and live config reloads.
- Eliminated bright-white headers, dropdowns, and scrollbars in Dark Mode (`UiThemeApplier`): added owner-drawn `ListView` column headers/rows/gridlines and `ComboBox` `DropDownList` items, hardened `DataGridView` header selection/borders, and applied `uxtheme.dll` `SetWindowTheme` (`DarkMode_Explorer`, `DarkMode_ItemsView`, `DarkMode_CFD`) across dark-themed lists, dropdowns, inputs, and scrollable containers.
- Added a non-blocking duplicate-action warning in `Settings → Shortcuts` when assigning a hotkey to an action that already has another shortcut (`Valid — duplicate action` status in the list), while still allowing multiple hotkeys per action.
- Enlarged the default `Settings` window size (`860x580` minimum, `1160x760` default client size) and widened `Shortcuts` list columns so tables and warnings display comfortably.
- Fixed `ArgumentException` crashes when saving or reopening Settings with a custom font and switching to **Shortcuts** or other tabs by guarding WinForms `Control.Font` value-equality reuse before disposing replaced fonts in `UiThemeApplier` and `AppearancePage.UpdatePreviewFonts`, resetting inherited fonts safely before cleanup, and probing `FontFamily.IsStyleAvailable` cleanly in `CreateFontSafe`.
- Enabled `PerMonitorV2` High-DPI awareness across `App.Windows` (`<ApplicationHighDpiMode>PerMonitorV2</ApplicationHighDpiMode>` and `Application.SetHighDpiMode`), with DPI-scaled `SettingsForm.CreateDefault` dimensions and dynamically measured Privacy Curtain HUD sizing so custom fonts render sharply without blur.
- Surfaced clear user warnings (tray warning title/balloon plus an amber Privacy Curtain HUD banner) whenever a configured custom Privacy Curtain image or GIF fails to load and falls back to the solid black screen.
- Displayed friendly **Lockdown All** and **End Lockdown / Restore All** labels across `Settings → Shortcuts` and `Settings → Lockdown` in place of raw `panic.all` / `panic.restore` strings while preserving `config.json` v1 identifiers.
- Added a bounded 2-second async preflight timeout for UNC (`\\server\share\...`) launch targets in `LaunchActionHandler` so unreachable network shares fail promptly without stalling dispatch.
- Scrubbed user profile paths (`<Drive>:\Users\<name>` and `%USERPROFILE%`, including JSON-escaped paths) line-by-line across exported `app-logs/` and `service-logs/` in `LocalLogExporter` (`ExportToZip` and `ExportToDirectory`).
- Fixed excessive vertical spacing and clipped `Live Preview` in `Settings → Appearance` by clearing WinForms container `DefaultSize` floors (`Size = Size.Empty`), keeping Privacy Curtain controls compact and enabling `AutoScroll` on the preview card.
- Logged Raw Input hotkey subscriber exceptions through tray diagnostics instead of swallowing them silently while keeping the listener loop active.
- Escaped embedded quotes around `ServiceExe` in `tools/install/install-service.ps1` so `DeviceControlService` stores a quoted `BINARY_PATH_NAME` (`CWE-428`) and verifies it via `sc.exe qc`.
- Updated `installer/install.ps1` to note browser Mark-of-the-Web (`Zone.Identifier`) files, request a non-elevated first tray launch via the desktop Explorer shell, treat launch cancellation (e.g. SmartScreen) as a non-fatal warning, and document `Unblock-File` in `README.md` Quick Start and `installer/README-INSTALL.txt`.
- Replaced internal layer-number shorthand with plain terms (`Software / OS`, `Hardware disable`) across the Settings `Logs` detail panel and public documentation.

## [1.0.0] - 2026-11-28

First public `v1.0.0` release of **Device Control** — verified on a clean Windows 11 Pro 24H2 (build `26100.4349`) Hyper-V VM (`M5-1` Admin & Standard User, `M5-3` install/upgrade/uninstall, and `M5-2b` `AppKill`, `ServiceStop`, `ServiceKill`, `PostRebootVerify`, and `new-app-instance` recovery), plus 392 Core unit tests and 813 Windows integration tests.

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
  - `Mic` software Core Audio endpoint mute across all active capture endpoints with a 2 s off-state guard on endpoint changes.
  - `Bluetooth` WinRT `Windows.Devices.Radios` toggle (`off`/`on`/`toggle`) with readback verification and hardware/policy `Disabled`/`Unknown` protection.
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
  - `Camera` hardware device disable via SetupAPI (`Camera` + `Image`/`usbvideo`) discovery, pinned `System32\pnputil.exe` disable/enable, and CfgMgr32 readback.
  - `WiFi` and `Ethernet` hardware physical-adapter disable/enable (SetupAPI/CfgMgr32 + IP Helper API `GetAdaptersAddresses`, link/route/DNS recovery verification, and sole-connection warning).
  - Atomic `state.json` v1 store with record-before-mutate invariant, empty-means-deleted cleanup, corrupt-file quarantine, and `RestorerRegistry` covering all 5 families (`mic`, `camera`, `bluetooth`, `wifi`, `ethernet`).
  - Automatic recovery on clean app exit, 60 s watchdog (10 s app heartbeat, 5 s poll, 30 s retry on transient failure), and 120 s boot-grace restoration after reboot/power loss.
- **Installer, Verification & Documentation (`M5`):**
  - Self-contained `win-x64` release packager, installer, and uninstaller (`installer/build-release.ps1`, `installer/install.ps1`, `installer/uninstall.ps1`) preserving existing user `config.json` / `theme.json` on upgrade and enforcing the `state.json` uninstall guard.
  - Malformed IPC fuzz test suite (`tests/Integration.Windows/Fuzz/`) and disposable-VM crash/power-loss test harness (`tools/vm-harness/Invoke-VmCrashMatrix.ps1`).
  - Documentation suite: [README.md](README.md), [docs/release.md](docs/release.md) (unsigned `v1.0.0` decision & verification guide), [docs/trust-model.md](docs/trust-model.md), [docs/faq.md](docs/faq.md), and `.github/ISSUE_TEMPLATE/bug_report.md`.
