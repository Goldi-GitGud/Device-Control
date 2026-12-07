# Device Control

A Windows privacy and device-control tray utility with automatic crash and reboot recovery. Cut or restore your microphone, camera, Bluetooth, WiFi, Ethernet, trigger **Lockdown**, pull up a fullscreen **Privacy Curtain**, launch apps or scripts, or play audio cues from a global hotkey or the dashboard.

- **Zero third-party dependencies** — Built using only .NET 10, Windows APIs, and WinForms.
- **Target OS:** Windows 10 version 2004 or newer / Windows 11 x64.
- **License:** MIT ([LICENSE](LICENSE)).

---

## Features

- **Global Hotkeys & Extra Input Triggers** — Trigger actions system-wide across desktop apps and games using keyboard combos, mouse side/middle buttons, XInput gamepad buttons/chords, or MIDI Note/CC triggers, with built-in conflict checks for keyboard shortcuts.
- **Controlled Devices** — Cut, restore, or toggle your microphone, camera, virtual cameras, Bluetooth, WiFi, and Ethernet independently (all matching devices or a chosen target device) with verified OS status readback.
- **Lockdown & Named Profiles** — Cut selected device families together in one step, create reusable custom **Profiles** for specific workflows, trigger them from hotkeys or the tray menu, configure per-family stay-off persistence across clean exit or reboot, and restore every active change at once.
- **Automatic Recovery** — Turned-off devices auto-restore on exit, crash, or reboot by default (unless explicitly opted into stay-off persistence per family, which **End Lockdown / Restore All** and `--restore` always override).
- **Portable Service-Less Mode** — Run directly from any folder using `--portable` or a `portable.flag` file beside the executable without installing the Windows service or writing registry startup entries.
- **Privacy Curtain & Share Mirror** — Instantly cover active monitors—or only what viewers see inside a capturable D3D11/WGC **Share Mirror** window—with solid black, custom images/GIFs, or looping `.mp4`/`.webm` video while keeping a restore banner visible only to you.
- **OBS Privacy Scene** — Switch OBS Studio locally to a Privacy Scene and back on a hotkey over local OBS WebSocket v5 without covering your own monitor.
- **App, Script & Audio Actions** — Launch applications, run PowerShell scripts, open files or folders, or play audio cues on a hotkey.
- **Dynamic Tray Icon** — The custom **DC Shield** icon stays teal when idle and flips to red whenever any device or Privacy Curtain cut is active.
- **Built-In Settings Window** — Configure shortcuts, Lockdown membership, detected hardware, local logs, service setup, and appearance without editing JSON manually.

---

## What Is Supported

- **Hotkeys & Extra Triggers:** Modifier combinations using `Ctrl`, `Alt`, `Shift`, and `Win` paired with letter, number, navigation, Numpad, or `F1`–`F12` keys; standalone `F13`–`F24` keys; mouse side and middle buttons (`MouseX1`, `MouseX2`, `MouseMiddle`, with or without modifiers); XInput gamepad buttons and two-button chords (`GamepadA`–`GamepadRight`, `GamepadLBRB`, `GamepadBackStart`, `GamepadL3R3`); and MIDI Note/Control-Change triggers (`MidiNote0`–`MidiNote127`, `MidiCC0`–`MidiCC127`).
- **Controlled Devices:** Microphone, Camera, Virtual Camera (`vcam.off`, `vcam.on`, `vcam.toggle`), Bluetooth, WiFi, and Ethernet (`off`, `on`, `toggle`, plus Lockdown `panic.all`, custom `profile.<slug>` profiles, and Restore All `panic.restore`).
- **Lockdown Profiles:** Up to 32 named profiles (`profile.<slug>`) combining any mix of `mic`, `camera`, `vcam`, `bluetooth`, `wifi`, `ethernet`, `screen`, and `obs`, configured in `Settings → Lockdown` (including a `Meeting Privacy` preset) and runnable from hotkeys or `Tray → Profiles`.
- **Privacy Curtain & Share Mirror:** Solid near-black screen as the default and automatic fallback; custom `.png`, `.jpg`, `.jpeg`, `.bmp`, animated `.gif`, and looping `.mp4` / `.webm` video backgrounds (up to 250 MB, muted by default with an optional **Video sound** toggle) with `Fit`, `Stretch`, and `Center` scaling; primary-only or multi-monitor coverage; and a resizable D3D11/WGC **Share Mirror** window (`Tray → Open Share Mirror` / `Settings → Appearance`) for viewer-only Privacy Curtain sharing in Discord, Zoom, Teams, or OBS.
- **OBS Privacy Scene:** `obs.privacy.off`, `obs.privacy.on`, and `obs.privacy.toggle` over local loopback OBS WebSocket v5 (`127.0.0.1`, `localhost`, `::1`, port `4455` by default), configured in `Settings → Appearance → OBS Scene...`.
- **Audio Cues:** `.wav`, `.mp3`, `.m4a`, `.aac`, `.wma`, and `.flac` audio files.
- **Launches:** `.exe` executables with arguments, `.ps1` PowerShell scripts, documents, and folders (`.bat` and `.cmd` scripts are blocked).
- **Appearance & Themes:** `System`, `Light`, `Dark` with native dark title bar, and `Custom` colors and fonts persisted in `%LocalAppData%\DeviceControl\theme.json`.
- **Settings Tabs:** `Status`, `Shortcuts`, `Lockdown`, `Hardware`, `Logs`, `Service & Setup`, and `Appearance`.
- **Operating System:** Windows 10 version 2004 (build 19041) or newer and Windows 11 x64.
- **Portable Execution:** Optional `--portable` flag or `portable.flag` marker beside the executable, storing config, theme, OBS settings, and logs in `data\` beside the executable (`mic`, `bluetooth`, Privacy Curtain, OBS Privacy Scene, launches, audio cues, and local profiles run without the service; `camera`, `wifi`, and `ethernet` require the installed service).

---

## How It Works

### Global Hotkeys

- **Global Hotkeys & Extra Triggers:** Keyboard and mouse triggers (`MouseX1`, `MouseX2`, `MouseMiddle`) are captured via Win32 Raw Input instead of a low-level hook (`WH_KEYBOARD_LL`), while optional XInput (`xinput1_4.dll` / `xinput9_1_0.dll`) and Windows MIDI (`winmm.dll`) listeners start only when gamepad or MIDI triggers are configured. A 300 ms dispatcher repeat guard prevents double firing, and `RegisterHotKey` conflict probes check keyboard combos before saving.

### Device Control & Verified Readback

Status never guesses `Off` from intent—each action reads back the real OS state after executing, and you can target either all devices in a family (`auto`) or a specific device in `Settings → Hardware` or per shortcut action in `Settings → Shortcuts`:

- **Microphone (`mic.*`):** Mutes active Core Audio capture endpoints via `IAudioEndpointVolume.SetMute` in the user session (all matching endpoints or a chosen endpoint ID/name, with 1 s / 50 ms polled readback tolerance for slower Bluetooth headsets) and arms a 2-second off-state guard to mute newly connected or switched capture endpoints.
- **Camera (`camera.*`) & Virtual Cameras (`vcam.*`):** Enumerates `Camera`, `Image` (`usbvideo`), and virtual camera drivers inside `DeviceControlService`, disables or enables via pinned `System32\pnputil.exe` (matching strictly inside freshly enumerated family hardware), and verifies state via `CfgMgr32` (`CM_Get_DevNode_Status`). Dedicated `vcam.*` actions target OBS Virtual Camera (`obs-virtualcam` via loopback OBS WebSocket v5) plus detected PnP virtual camera drivers (such as DroidCam, ManyCam, Iriun, NVIDIA Broadcast, Camo, Snap Camera, and XSplit VCam) without turning off physical webcams.
- **Bluetooth (`bluetooth.*`):** Toggles radios via WinRT `Windows.Devices.Radios` with fresh `GetRadiosAsync` readback, leaving hardware- or policy-`Disabled` and `Unknown` radios untouched.
- **WiFi (`wifi.*`) & Ethernet (`ethernet.*`):** Targets physical WLAN and wired Ethernet adapters (all matching or a specific adapter instance/GUID/description, always skipping virtual, loopback, and tunnel adapters) via pinned `System32\pnputil.exe`, `CfgMgr32` verification, and post-enable link/gateway/DNS checks. Both families are never cut together in a single `wifi.*` or `ethernet.*` action, and cutting the machine's sole active connection logs `network.sole_connection_cut` with a warning while proceeding so Lockdown stays guaranteed.

### Lockdown & Automatic Recovery

**Lockdown** (`panic.all`) runs `.off` actions in parallel for every family listed in `settings.panic.includes` within a 15 s composite budget and reports honest `Ok`, `Partial`, or `Failed` per-family results. Custom **Named Profiles** (`profiles[]` in `config.json`, `profile.<slug>`) use the same parallel composite runner for any chosen combination of device cuts, Privacy Curtain (`screen.off`), and OBS Privacy Scene (`obs.privacy.off`), and appear under `Tray → Profiles` as well as in the **Shortcuts** dropdown.

Before mutating hardware state, Device Control writes prior state atomically to `%ProgramData%\DeviceControl\state\state.json`. Active cuts are handled across four protection layers (and optional per-family `Settings → Hardware` stay-off flags if you intentionally opt a family out of automatic restore across clean exit or crash/reboot):

- **Clean exit or manual restore:** Normal tray exit respects per-family `Keep off on clean exit` flags (`WiFi` and `Ethernet` default to auto-restore). Clicking **End Lockdown / Restore all** (tray menu or Dashboard), triggering `panic.restore`, or running `DeviceControl.App.Windows.exe --restore` always forces restoration of *all* recorded and persisted cuts and dismisses any active Privacy Curtain.
- **Sub-second crash recovery:** `DeviceControlService` watches the connected tray app's OS process handle and restores non-persisted changes in under 1 second if the tray process exits unexpectedly.
- **Watchdog fallback:** If the tray app hangs without exiting, missing its 10 s heartbeats for 60 s triggers restoration for all non-persisted cuts.
- **Boot grace:** After a reboot or service restart, if no tray app reconnects within 120 s, `DeviceControlService` restores all non-persisted entries regardless of prior session state (keeping persisted families flagged with the tray `"Persisted OFF: ..."` warning until restored manually).

### Privacy Curtain & Share Mirror

Triggered by `screen.off`, `screen.on`, or `screen.toggle` (excluded from **Lockdown** by default), Privacy Curtain operates in two modes:

- **Share Mirror (Viewer-Only Mode):** Open `Tray → Open Share Mirror` (or `Settings → Appearance → Share Mirror` with monitor selector) to stream a chosen display via Direct3D11 + Windows Graphics Capture (`WGC`) inside a capturable window for Discord, Zoom, Teams, or OBS. While Share Mirror is open, activating Privacy Curtain swaps what viewers see inside the mirror window to solid black, custom image/GIF, or looping `.mp4`/`.webm` video while leaving your real monitor clear.
- **Fullscreen Overlay Mode:** When Share Mirror is closed, Privacy Curtain covers every active monitor (or only your primary monitor when configured) with a borderless topmost overlay. Custom images/GIFs and looping `.mp4` / `.webm` videos fall back automatically to solid near-black if missing, unreadable, oversized, or corrupt (with a tray and HUD warning), and a capture-excluded (`WDA_EXCLUDEFROMCAPTURE`) top pill stays visible only to you to restore on double-click.

### OBS Privacy Scene

When streaming or recording with OBS Studio, `obs.privacy.off`, `obs.privacy.on`, and `obs.privacy.toggle` connect over local loopback WebSocket v5 (`ws://127.0.0.1:4455` by default) to switch OBS to your configured **Privacy Scene** (`BRB`, muted/blur scene, etc.) while remembering your prior scene to switch back cleanly—leaving your own monitor clear without blocking your view. Settings live in `%LocalAppData%\DeviceControl\obs.json` (`Settings → Appearance → OBS Scene...`), with any OBS WebSocket password stored encrypted for your Windows user account via DPAPI (`CryptProtectData`). Remote non-loopback hosts are rejected by design.

### Launches & Audio Cues

- **Launches:** Executes `.exe` files directly (`UseShellExecute=false`) with verbatim argument lists, runs `.ps1` scripts in a visible console via pinned `C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File`, and opens documents or folders through the Windows shell (`UseShellExecute=true`, no arguments).
- **Audio cues:** Plays `.wav` files directly through `winmm.dll` `PlaySound` and `.mp3`, `.m4a`, `.aac`, `.wma`, and `.flac` files through built-in Windows `MediaPlayer` in the user session, always stopping prior playback first so cues never overlap.

### Privilege Split & Local Diagnostics

Everyday actions—Raw Input hotkeys/mouse buttons, XInput gamepad and MIDI listeners, Mic mute, Bluetooth radio toggle, Privacy Curtain, OBS Privacy Scene & Virtual Camera WebSocket control (`ws://127.0.0.1:4455`), launches, audio cues, and the Settings UI—run under your standard unprivileged user account without UAC prompts. Only hardware device disable/enable (`camera`, PnP virtual cameras, `wifi`, `ethernet`) and tamper-resistant recovery run inside `DeviceControlService` (`LocalSystem` in Session 0). The **Logs** tab reads local JSONL files and exports local sanitized diagnostic `.zip` bundles (redacting launch arguments and scrubbing `%USERPROFILE%` paths across config and exported logs) without sending any data off your machine (see [docs/trust-model.md](docs/trust-model.md)).

When launched with `--portable` or when a `portable.flag` file is present beside `DeviceControl.App.Windows.exe`, Device Control skips connecting to `DeviceControlService`, keeps all configuration/theme/OBS/log files inside `<exe-dir>\data\`, disables Windows logon autostart writes, restores any locally muted microphones, Bluetooth cuts, Privacy Curtain, and OBS Virtual Camera stops on **End Lockdown / Restore All** or clean exit, and immediately returns a clear service-required message if a camera, PnP virtual camera driver, WiFi, or Ethernet action is invoked.

---

## Quick Start

### Option A: From a Release Package *(recommended)*

Download `DeviceControl-v1.0.0-win-x64.zip` and `SHA256SUMS.txt` from [GitHub Releases](https://github.com/Goldi-GitGud/Device-Control/releases):

1. Verify the archive checksum against `SHA256SUMS.txt` (see [docs/release.md](docs/release.md)):
   ```powershell
   Get-FileHash .\DeviceControl-v1.0.0-win-x64.zip -Algorithm SHA256
   ```
2. Optional after verifying the hash: clear the internet Mark-of-the-Web tag so Windows SmartScreen does not block the extracted app on launch:
   ```powershell
   Unblock-File .\DeviceControl-v1.0.0-win-x64.zip
   ```
3. Extract the archive and run the installer from the extracted folder in an elevated 64-bit PowerShell prompt:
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

On first launch, if `%LocalAppData%\DeviceControl\config.json` does not exist, Device Control creates a usable default config with `Ctrl+Alt+M` (`mic.toggle`) and `Ctrl+Alt+O` (`mic.off`). Open **Settings...** from the tray icon to configure all shortcuts, Lockdown families, appearance, and diagnostics without editing JSON manually (see [config/sample.json](config/sample.json) for the full schema example).

**4. Uninstall the service cleanly:**

Restore any turned-off devices first (via tray **End Lockdown / Restore all**, clean app exit, or `--restore`), then run in elevated 64-bit PowerShell:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\install\uninstall-service.ps1
```

Pass `-RemoveData` to also remove `%ProgramData%\DeviceControl` (logs and state). See [docs/faq.md](docs/faq.md) for the `state.json` uninstall safety guard.

---

## CLI Options

`DeviceControl.App.Windows.exe` supports the following command-line flags:

| Flag | Behavior | Exit Codes |
|---|---|---|
| `--config <path>` (or `--config=<path>`) | Run the tray app against an explicit JSON configuration file instead of `%LocalAppData%\DeviceControl\config.json` (or `data\config.json` in portable mode). | `0` normal exit, `1` startup error |
| `--portable` | Start in service-less portable mode (also activated automatically when `portable.flag` exists beside the executable), storing settings, theme, OBS config, and logs in `data\` beside the executable and disabling registry logon autostart writes. Camera/WiFi/Ethernet actions require the installed service. | `0` normal exit, `1` startup error |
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
                                  Logging, Recovery reporter, Startup, Status, Tray, 7-tab WinForms UI
                                  (net10.0-windows10.0.19041.0)
  Service.Windows/                Session 0 LocalSystem service (raw Win32 SCM, OutputType=Exe):
                                  Actions (Camera/Virtual Camera, Network, Bluetooth/Mic
                                  restorers), Hosting, Ipc server, Logging, Recovery, State
                                  (net10.0-windows10.0.19041.0)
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
- **[docs/faq.md](docs/faq.md)** — Answers on SmartScreen/Defender warnings, UAC prompts, `Unknown`/`Partial` status, devices refusing disable, fullscreen game hotkeys & `Win+D` conflict blocking, network Lockdown & recovery timings, `.ps1` launches, Dark Mode / `theme.json`, and safe uninstallation.
- **[docs/release.md](docs/release.md)** — Release packaging, code-signing decision (`v1.0.0` unsigned + `SHA256SUMS.txt`), and user checksum verification guide.
- **[CHANGELOG.md](CHANGELOG.md)** — Release notes and version history.
