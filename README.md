# Device Control

A Windows privacy and device-control tray utility paired with a Session 0 `LocalSystem` recovery service. One global hotkey (or Settings dashboard click) cuts or restores your microphone, camera, Bluetooth, WiFi, Ethernet, or all of them together via `Panic All`, plus user-session app/script launches and `.wav` audio cues.

- **Zero third-party NuGet dependencies** — built solely on .NET 10, the Windows SDK targeting pack (`net10.0-windows10.0.19041.0`), raw Win32/COM/WinRT interop, and in-box WinForms.
- **Target OS:** Windows 10 version 2004 (build 19041) or newer / Windows 11 x64.
- **License:** MIT ([LICENSE](LICENSE)).

---

## Features

- **Fast Global Hotkeys (Raw Input + `F13`–`F24`)**
  - Uses Win32 Raw Input (`RegisterRawInputDevices`) so hotkeys fire across normal desktop apps, elevated focus, non-US layouts, and borderless/exclusive fullscreen games where `RegisterHotKey` fails (without installing a low-level `WH_KEYBOARD_LL` keyboard hook).
  - Supports modifier combinations (`Ctrl`, `Alt`, `Shift`, `Win`) and `F13`–`F24` keys, with `MOD_NOREPEAT` + a 300 ms dispatcher repeat guard.
  - Runs `RegisterHotKey` conflict checks on startup, reload, and live inside the `Shortcuts` tab so reserved OS/app combos (such as `Win+D`) are surfaced and blocked before saving.
- **Five Controlled Device Families (`off` / `on` / `toggle`, verified readback)**
  - **Mic (`mic.*`) — L1 Core Audio endpoint mute + 2 s guard:** Mutes every active capture endpoint via `IAudioEndpointVolume.SetMute` in the user session (with a 1 s / 50 ms polled readback tolerance for lagging Bluetooth headsets) and arms a 2-second off-state guard that mutes newly plugged/activated capture endpoints while mic is off.
  - **Camera (`camera.*`) — L2 PnP device disable:** Enumerates `Camera` and `Image` (`usbvideo` driver) SetupAPI classes in the `LocalSystem` service, toggles via pinned `System32\pnputil.exe`, and verifies state via `CfgMgr32` (`CM_Get_DevNode_Status`) rather than trusting exit codes.
  - **Bluetooth (`bluetooth.*`) — L1 WinRT radio toggle:** Toggles Bluetooth radios via `Windows.Devices.Radios` with fresh `GetRadiosAsync` readback; never writes to hardware- or policy-`Disabled` or `Unknown` radios.
  - **WiFi (`wifi.*`) & Ethernet (`ethernet.*`) — L2 PnP disable with sole-connection safeguard:** Targets physical WLAN and wired Ethernet adapters (excluding virtual/loopback/tunnel adapters) via pinned `System32\pnputil.exe` + `CfgMgr32` readback + post-enable link/gateway/DNS recovery checks. Never disables both WiFi and Ethernet in a single call, and logs/surfaces a clear warning while proceeding if cutting the machine's sole active connection.
- **`Panic All` & `Unpanic / Restore All` (`panic.all` / `panic.restore`)**
  - Fans out `.off` actions in parallel for all configured families in `settings.panic.includes` (default: `mic`, `camera`, `bluetooth`, `wifi`, `ethernet`) within a 15 s composite budget and reports honest `Ok`, `Partial`, or `Failed` per-family results.
  - **Hardware-off never persists across crash or reboot:** every hardware/mechanism change is recorded atomically in `%ProgramData%\DeviceControl\state\state.json` *before* (or immediately upon) mutation and automatically restored on clean exit, **60 s** watchdog expiration (`10 s` app heartbeat), **120 s** boot grace after reboot/service start, tray **Unpanic / Restore all**, or `--restore`.
- **User-Session Launches & `.wav` Audio Cues**
  - **Launches:** Starts `.exe` executables directly (`UseShellExecute=false` with verbatim `ArgumentList`), runs `.ps1` scripts in a visible console via pinned `C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File`, and opens documents/folders via the Windows shell (`UseShellExecute=true`, no arguments). `.bat` and `.cmd` batch scripts remain blocked.
  - **Audio cues:** Plays `.wav` files in the user session via `winmm.dll` `PlaySound`, stopping any previous sound first so cues do not overlap.
- **7-Tab In-Box WinForms Settings UI**
  1. **Status** — Live verified per-family state (`Unknown`, `Off`, `On`), last mechanism/result/duration, and manual `On` / `Off` / `Toggle` / `Panic All` / `Unpanic / Restore All` buttons.
  2. **Shortcuts** — Interactive key capture, inline validation, live external conflict blocking, binding editor for built-in/custom actions, and a preview/test trigger button.
  3. **Panic** — Configure which device families participate in `panic.all`, with inline warnings when `wifi` or `ethernet` is included.
  4. **Hardware** — Asynchronous read-only view of detected hardware per family (v1 targets all matching devices per family via `"auto"`).
  5. **Logs** — Local viewer for app and service JSONL logs with level/action/result filtering and local `.zip`/folder diagnostic bundle export (sanitizing Launch arguments and `%USERPROFILE%` paths in `config-sanitized.json`).
  6. **Service & Setup** — Per-user logon autostart toggle, `LocalSystem` service rationale, SmartScreen/AV/UAC trust summary, live service status probe, and safe UAC-elevated **Repair** / **Uninstall** via admin-owned scripts.
  7. **Appearance** — Switch between `System`, `Light`, `Dark` (with native Windows 10/11 dark window title bar), or `Custom` colors and fonts persisted at `%LocalAppData%\DeviceControl\theme.json`.

---

## Quick Start

### Option A: From a Release Package *(recommended)*

Download `DeviceControl-v1.0.0-win-x64.zip` and `SHA256SUMS.txt` from [GitHub Releases](https://github.com/Goldi-GitGud/Device-Control/releases):

1. Verify the archive checksum against `SHA256SUMS.txt` (see [docs/release.md](docs/release.md)):
   ```powershell
   Get-FileHash .\DeviceControl-v1.0.0-win-x64.zip -Algorithm SHA256
   ```
2. Extract the archive and run the installer from the extracted folder in an elevated 64-bit PowerShell prompt:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

### Option B: Build and Install from Source

**Prerequisites:**
- Windows 10 version 2004 (19041) or newer / Windows 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/) (`global.json` pins `10.0.403`)

**1. Build and run automated tests (`-c Release`):**

```powershell
dotnet build DeviceControl.sln -c Release
dotnet test tests\Core.Tests\Core.Tests.csproj -c Release
dotnet test tests\Integration.Windows\Integration.Windows.csproj -c Release
```

> Always build and run with `-c Release` (and ensure any running tray instance is stopped or updated) so `bin\Release` does not lag behind source changes.

**2. Install the `LocalSystem` recovery service (elevated 64-bit PowerShell):**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\install\install-service.ps1
```

This publishes `src\Service.Windows` in `Release`, installs binaries to `%ProgramFiles%\DeviceControl\service`, stages admin-owned maintenance scripts in `%ProgramFiles%\DeviceControl\install`, applies hardened ACLs to `%ProgramData%\DeviceControl`, and registers/starts `DeviceControlService` (`LocalSystem`, `AUTO_START`, crash restart recovery).

**3. Launch the tray app:**

```powershell
.\src\App.Windows\bin\Release\net10.0-windows10.0.19041.0\DeviceControl.App.Windows.exe
```

On first launch, if `%LocalAppData%\DeviceControl\config.json` does not exist, Device Control creates a usable default config with `Ctrl+Alt+M` (`mic.toggle`) and `Ctrl+Alt+O` (`mic.off`). Open **Settings...** from the tray icon to configure all shortcuts, panic families, appearance, and diagnostics without editing JSON manually (see [config/sample.json](config/sample.json) for the full schema example).

**4. Uninstall the service cleanly:**

Restore any turned-off devices first (via tray **Unpanic / Restore all**, clean app exit, or `--restore`), then run in elevated 64-bit PowerShell:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\install\uninstall-service.ps1
```

Pass `-RemoveData` to also remove `%ProgramData%\DeviceControl` (logs and state). See [docs/faq.md](docs/faq.md) for the `state.json` uninstall safety guard.

---

## CLI Options

`DeviceControl.App.Windows.exe` supports the following command-line flags:

| Flag | Behavior | Exit Codes |
|---|---|---|
| `--config <path>` (or `--config=<path>`) | Run the tray app against an explicit JSON configuration file instead of `%LocalAppData%\DeviceControl\config.json`. | `0` normal exit, `1` startup error |
| `--restore` | One-shot restore command: connects to `DeviceControlService` over IPC, triggers `restore` for all recorded mechanisms/devices, and exits without creating a tray icon. | `0` fully restored, `1` service answered with partial/failed/incomplete restore, `2` service unavailable or timed out |
| `--shutdown` | Signals a running tray instance in the current user session to exit cleanly (performing its clean-exit restore) and waits up to 5 s. | `0` clean shutdown, `1` timed out waiting for exit, `2` no running instance found |

---

## Repository Map

```text
DeviceControl.sln                 Solution file (Core, App.Windows, Service.Windows, tests)
Directory.Build.props             Shared compiler settings (nullable, warnings-as-errors, deterministic)
global.json                       Pinned .NET 10 SDK version (10.0.403)
config/sample.json                Reference v1 config covering all built-in, launch, and audio actions
src/
  Core/                           Zero-Windows-dependency core: Actions, Audio, Config, Hotkeys, Ipc,
                                  Logging, Models, Panic, Status (net10.0)
  App.Windows/                    User-session tray app: Actions, Hotkeys (Raw Input), Ipc client,
                                  Logging, Recovery reporter, Startup, Status, Tray, 7-tab WinForms Ui
                                  (net10.0-windows10.0.19041.0)
  Service.Windows/                Session 0 LocalSystem service (raw Win32 SCM, OutputType=Exe):
                                  Actions (Camera, Network, Bluetooth/Mic restorers), Hosting,
                                  Ipc server, Logging, Recovery, State (net10.0-windows10.0.19041.0)
tests/
  Core.Tests/                     xUnit v2 unit tests for Core
  Integration.Windows/            xUnit v2 Windows integration, UI, fuzz, stress, and acceptance suites
installer/                        Release packager, self-contained install.ps1, uninstall.ps1, README-INSTALL.txt
tools/
  install/                        install-service.ps1, uninstall-service.ps1, service-install-common.ps1
  vm-harness/                     Disposable-VM crash & reboot harness (Invoke-VmCrashMatrix.ps1)
docs/                             Project documentation (indexed below)
```

---

## Documentation Index

- **[docs/trust-model.md](docs/trust-model.md)** — Security architecture, IPC/ACL/elevated-script boundaries, and explicit trust limits.
- **[docs/faq.md](docs/faq.md)** — Answers on SmartScreen/Defender warnings, UAC prompts, `Unknown`/`Partial` status, devices refusing disable, fullscreen game hotkeys & `Win+D` conflict blocking, network panic & recovery timings, `.ps1` launches, Dark Mode / `theme.json`, and safe uninstallation.
- **[docs/release.md](docs/release.md)** — Release packaging, code-signing posture (`v1.0.0` unsigned + `SHA256SUMS.txt`), and user checksum verification guide.
- **[CHANGELOG.md](CHANGELOG.md)** — Detailed release notes for `v1.0.0`.

---

## Release Verification (`v1.0.0`)

- **Automated test suite:** `392` Core unit tests and `813` Windows integration, UI, IPC fuzz, stress, and installer tests (`dotnet test -c Release`).
- **Clean Windows 11 VM verification:** Fresh install, upgrade preserving `config.json`/`theme.json`, Standard User vs Administrator UAC behavior, 7-tab Settings UI, clean uninstall, watchdog crash recovery, service stop/kill recovery, and hard-reset boot recovery verified on Windows 11 Pro 24H2 (build `26100.4349`, zero dev tools installed).
