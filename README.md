# Device Control

Instant privacy kill-switches and screen-sharing protection for Windows—controlled from **global hotkeys**, **mouse side buttons**, **gamepad buttons**, **MIDI pads**, or the tray menu, with automatic crash and reboot recovery so you never lock yourself out.

- **Global hotkeys & extra triggers** — Bind keyboard combos (including Numpad and `F13`–`F24`), mouse side/middle buttons, XInput controller buttons/chords, or MIDI Note/CC inputs that work system-wide, even inside fullscreen games.
- **Hardware & radio kill-switches** — Mute microphones, disable cameras or virtual cameras, toggle Bluetooth, cut WiFi or Ethernet (all devices or a chosen device), or trigger one-click **Lockdown** and custom **Profiles**.
- **Privacy Curtain, Share Mirror & OBS** — Instantly cover your screen—or hide only what viewers see in Discord, Zoom, Teams, or OBS via **Share Mirror**—behind solid black, an image/GIF, or looping video, or switch OBS Studio to a **Privacy Scene**.
- **Automatic recovery by default** — Turned-off devices automatically restore when you exit cleanly, if the app crashes, or after a reboot (unless you opt a specific device family into staying off until manually restored).

Windows 10 (2004+) / Windows 11 x64 · Full service install or Portable mode · [MIT License](LICENSE)

---

## Quick Start

### Option A: Download a Release *(recommended)*

Download the latest release archive (such as `DeviceControl-v1.0.0-win-x64.zip`) and `SHA256SUMS.txt` from [GitHub Releases](https://github.com/Goldi-GitGud/Device-Control/releases):

1. Verify the archive checksum against `SHA256SUMS.txt` (see [docs/release.md](docs/release.md)):
   ```powershell
   Get-FileHash .\DeviceControl-v1.0.0-win-x64.zip -Algorithm SHA256
   ```
2. Optional after verifying the hash: clear the internet Mark-of-the-Web tag so Windows SmartScreen does not block the extracted app on first launch:
   ```powershell
   Unblock-File .\DeviceControl-v1.0.0-win-x64.zip
   ```
3. Extract the archive and run the installer from the extracted folder in an elevated 64-bit PowerShell prompt:
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

### Option B: Portable Mode *(no service installation)*

Run `DeviceControl.App.Windows.exe --portable` (or place an empty `portable.flag` file beside `DeviceControl.App.Windows.exe`). Portable mode stores settings, themes, OBS config, and logs in `data\` beside the executable and avoids writing Windows logon startup entries. Mic mute, Bluetooth toggle, Privacy Curtain / Share Mirror, OBS Privacy Scene, audio cues, launches, and local profiles work out of the box; camera, PnP virtual camera, WiFi, and Ethernet hardware disable require the installed service.

### Option C: Build and Install from Source

**Prerequisites:**
- Windows 10 version 2004 (build 19041) or newer / Windows 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/) (`global.json` pins `10.0.403`)

**1. Build and run automated tests (`-c Release`):**

```powershell
dotnet build DeviceControl.sln -c Release
dotnet test tests\Core.Tests\Core.Tests.csproj -c Release
dotnet test tests\Integration.Windows\Integration.Windows.csproj -c Release
```

> Always build and run with `-c Release` (and ensure any running tray instance is stopped or updated) so `bin\Release` does not lag behind source changes.

**2. Install the recovery service (elevated 64-bit PowerShell):**

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\install\install-service.ps1
```

This publishes `src\Service.Windows` in `Release`, installs binaries to `%ProgramFiles%\DeviceControl\service`, stages admin-owned maintenance scripts in `%ProgramFiles%\DeviceControl\install`, applies hardened ACLs to `%ProgramData%\DeviceControl`, and registers/starts `DeviceControlService` (`LocalSystem`, `AUTO_START`, crash restart recovery). When updating an existing source build later, exit the tray app, rebuild `-c Release`, and re-run elevated `tools\install\install-service.ps1` without `-RepairInstalled` so the installed service binaries are replaced.

**3. Launch the tray app:**

```powershell
.\src\App.Windows\bin\Release\net10.0-windows10.0.19041.0\DeviceControl.App.Windows.exe
```

On first launch, if `%LocalAppData%\DeviceControl\config.json` does not exist, Device Control creates a usable default config with `Ctrl+Alt+M` (`mic.toggle`) and `Ctrl+Alt+O` (`mic.off`). Right-click the tray icon and open **Settings...** to configure shortcuts, profiles, hardware targeting, themes, and self-check diagnostics visually without editing JSON manually (see [config/sample.json](config/sample.json) for the full configuration schema).

**4. Uninstall cleanly:**

Restore any turned-off devices first (via tray **End Lockdown / Restore all**, clean app exit, or `--restore`), then run in elevated 64-bit PowerShell:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\install\uninstall-service.ps1
```

Pass `-RemoveData` to also remove `%ProgramData%\DeviceControl` (logs and state). See [docs/faq.md](docs/faq.md) for the `state.json` uninstall safety guard.

---

## Features & What Is Supported

- **Hotkeys & Extra Input Triggers**
  - Keyboard shortcuts combining `Ctrl`, `Alt`, `Shift`, and `Win` with letters, numbers, navigation keys, distinct Numpad keys (`Num0`–`Num9`, `NumAdd`, `NumSubtract`, `NumMultiply`, `NumDivide`, `NumDecimal`, plus `Numpad*` aliases), `F1`–`F12`, and standalone `F13`–`F24`—including inside fullscreen games.
  - Mouse side and middle buttons (`MouseX1`, `MouseX2`, `MouseMiddle`, standalone or with modifiers), XInput gamepad buttons and two-button chords (`GamepadA`–`GamepadRight`, `GamepadLBRB`, `GamepadBackStart`, `GamepadL3R3`), and MIDI Note/Control-Change triggers (`MidiNote0`–`MidiNote127`, `MidiCC0`–`MidiCC127`).
  - Live key/trigger capture in `Settings → Shortcuts`, built-in conflict checks, duplicate-action warnings, and a **Toggle / Off / On** mode selector.
- **Controlled Devices & Lockdown Profiles**
  - Independent **Off**, **On**, and **Toggle** controls for **Microphone**, **Camera**, **Virtual Camera** (`vcam.*` for OBS Virtual Camera and PnP virtual camera drivers), **Bluetooth**, **WiFi**, and **Ethernet**—either all matching devices or a specific chosen target per family or per shortcut action.
  - **Lockdown All** (`panic.all`) and **End Lockdown / Restore All** (`panic.restore`) plus up to 32 reusable **Named Profiles** (`profile.<slug>`, including a **Meeting Privacy** preset) runnable from hotkeys or `Tray → Profiles`.
  - Per-family stay-off options (`Keep off on clean exit` / `Keep off after crash / reboot`, with WiFi and Ethernet defaulting to auto-restore) and guaranteed manual override via **End Lockdown / Restore All** or `--restore`.
- **Privacy Curtain, Share Mirror & OBS Privacy Scene**
  - **Fullscreen Privacy Curtain** (`screen.*`) covering all monitors or primary monitor only, with a user-only restore banner hidden from screen capture and recordings.
  - **Share Mirror** (`Tray → Open Share Mirror` / `Settings → Appearance`) mirrors a chosen monitor in a resizable capturable window for Discord, Zoom, Teams, or OBS so toggling **Privacy Curtain** swaps what viewers see without hiding your own desktop.
  - Supports solid near-black default/fallback, custom images and animated GIFs (`.png`, `.jpg`, `.jpeg`, `.bmp`, `.gif`), and looping `.mp4` / `.webm` videos (up to 250 MB, `Fit` / `Stretch` / `Center` scaling, muted by default with an optional **Video sound** toggle).
  - **OBS Privacy Scene** (`obs.privacy.off`, `obs.privacy.on`, `obs.privacy.toggle`) switches OBS Studio between your live scene and a chosen Privacy Scene over local loopback WebSocket v5 (`127.0.0.1`, `localhost`, `::1`, port `4455` by default).
- **Launches & Audio Cues**
  - Launch `.exe` executables with custom arguments, run `.ps1` PowerShell scripts, or open folders and documents (`.bat` and `.cmd` scripts are blocked).
  - Play `.wav`, `.mp3`, `.m4a`, `.aac`, `.wma`, and `.flac` confirmation cues without overlapping prior audio.
- **Desktop UX, Themes & Diagnostics**
  - Custom **DC Shield** tray icon, hover status tooltip, logo-branded balloon notifications switching dynamically between **teal** (idle) and **red** (active cut), and built-in **Action sound** confirmation chimes (toggleable in `Settings → Appearance`) so fullscreen games give audio feedback even when desktop balloons are hidden.
  - Seven-tab WinForms Settings window (`Status`, `Shortcuts`, `Lockdown`, `Hardware`, `Logs`, `Service & Setup`, and `Appearance`) supporting `System`, `Light`, `Dark` (with native dark headers/dropdowns/title bar), and `Custom` themes in `%LocalAppData%\DeviceControl\theme.json`.
  - Read-only **Diagnostics & Self-Check** panel under `Settings → Service & Setup` (**Run Self-Check** and **Copy Report**) plus redacted local log bundle exports in `Settings → Logs`.

---

## Technical Details & Architecture

### Engineering Choices

- **Zero third-party dependencies** — Built exclusively on **.NET 10**, native Windows APIs (Win32, WinRT, Core Audio, SetupAPI/CfgMgr32, Direct3D11/DXGI, and Windows Graphics Capture), and WinForms with no external NuGet packages in application or service code.
- **Cross-platform Core foundation (`net10.0`)** — OS-agnostic configuration, hotkeys, action dispatch/compositing, JSONL logging, framed IPC contracts/client/router, atomic state persistence, and crash/reboot recovery coordination live in `DeviceControl.Core` ahead of future platform backends (`Core.Linux` for `v2.0.0`), while Windows hardware/service mechanics remain isolated in `DeviceControl.Shared.Windows`, `DeviceControl.App.Windows`, and `DeviceControl.Service.Windows`.

### How It Works

#### Global Hotkeys & Input Listeners

Keyboard and mouse triggers (`MouseX1`, `MouseX2`, `MouseMiddle`) are captured via Win32 Raw Input instead of a low-level hook (`WH_KEYBOARD_LL`), while optional XInput (`xinput1_4.dll` / `xinput9_1_0.dll`) and Windows MIDI (`winmm.dll`) listeners start only when gamepad or MIDI triggers are configured. A 300 ms dispatcher repeat guard prevents double firing, and `RegisterHotKey` conflict probes check keyboard combos before saving.

#### Device Control & Verified Readback

Status never guesses `Off` from intent—each action reads back the real OS state after executing, and you can target either all devices in a family (`auto`) or a specific device in `Settings → Hardware` or per shortcut action in `Settings → Shortcuts`:

- **Microphone (`mic.*`):** Mutes active Core Audio capture endpoints via `IAudioEndpointVolume.SetMute` in the user session (all matching endpoints or a chosen endpoint ID/name, with 1 s / 50 ms polled readback tolerance for slower Bluetooth headsets) and arms a 2-second off-state guard to mute newly connected or switched capture endpoints.
- **Camera (`camera.*`) & Virtual Cameras (`vcam.*`):** Enumerates `Camera`, `Image` (`usbvideo`), and virtual camera drivers inside `DeviceControlService`, disables or enables via pinned `System32\pnputil.exe` (matching strictly inside freshly enumerated family hardware), and verifies state via `CfgMgr32` (`CM_Get_DevNode_Status`). Dedicated `vcam.*` actions target OBS Virtual Camera (`obs-virtualcam` via loopback OBS WebSocket v5) plus detected PnP virtual camera drivers (such as DroidCam, ManyCam, Iriun, NVIDIA Broadcast, Camo, Snap Camera, and XSplit VCam) without turning off physical webcams.
- **Bluetooth (`bluetooth.*`):** Toggles radios via WinRT `Windows.Devices.Radios` with fresh `GetRadiosAsync` readback, leaving hardware- or policy-`Disabled` and `Unknown` radios untouched.
- **WiFi (`wifi.*`) & Ethernet (`ethernet.*`):** Targets physical WLAN and wired Ethernet adapters (all matching or a specific adapter instance/GUID/description, always skipping virtual, loopback, and tunnel adapters) via pinned `System32\pnputil.exe`, `CfgMgr32` verification, and post-enable link/gateway/DNS checks. Both families are never cut together in a single `wifi.*` or `ethernet.*` action, and cutting the machine's sole active connection logs `network.sole_connection_cut` with a warning while proceeding so Lockdown stays guaranteed.

#### Lockdown & Automatic Recovery

**Lockdown** (`panic.all`) runs `.off` actions in parallel for every family listed in `settings.panic.includes` within a 15 s composite budget and reports honest `Ok`, `Partial`, or `Failed` per-family results. Custom **Named Profiles** (`profiles[]` in `config.json`, `profile.<slug>`) use the same parallel composite runner for any chosen combination of device cuts, Privacy Curtain (`screen.off`), and OBS Privacy Scene (`obs.privacy.off`), and appear under `Tray → Profiles` as well as in the **Shortcuts** dropdown.

Before mutating hardware state, Device Control writes prior state atomically to `%ProgramData%\DeviceControl\state\state.json`. Active cuts are handled across four protection layers (and optional per-family `Settings → Hardware` stay-off flags if you intentionally opt a family out of automatic restore across clean exit or crash/reboot):

- **Clean exit or manual restore:** Normal tray exit respects per-family `Keep off on clean exit` flags (`WiFi` and `Ethernet` default to auto-restore). Clicking **End Lockdown / Restore all** (tray menu or Dashboard), triggering `panic.restore`, or running `DeviceControl.App.Windows.exe --restore` always forces restoration of *all* recorded and persisted cuts and dismisses any active Privacy Curtain.
- **Sub-second crash recovery:** `DeviceControlService` watches the connected tray app's OS process handle and restores non-persisted changes in under 1 second if the tray process exits unexpectedly.
- **Watchdog fallback:** If the tray app hangs without exiting, missing its 10 s heartbeats for 60 s triggers restoration for all non-persisted cuts.
- **Boot grace:** After a reboot or service restart, if no tray app reconnects within 120 s, `DeviceControlService` restores all non-persisted entries regardless of prior session state (keeping persisted families flagged with the tray `"Persisted OFF: ..."` warning until restored manually).

#### Privacy Curtain & Share Mirror

Triggered by `screen.off`, `screen.on`, or `screen.toggle` (excluded from **Lockdown** by default), Privacy Curtain operates in two modes:

- **Share Mirror (Viewer-Only Mode):** Open `Tray → Open Share Mirror` (or `Settings → Appearance → Share Mirror` with monitor selector) to stream a chosen display via Direct3D11 + Windows Graphics Capture (`WGC`) inside a capturable window for Discord, Zoom, Teams, or OBS. While Share Mirror is open, activating Privacy Curtain swaps what viewers see inside the mirror window to solid black, custom image/GIF, or looping `.mp4`/`.webm` video while leaving your real monitor clear.
- **Fullscreen Overlay Mode:** When Share Mirror is closed, Privacy Curtain covers every active monitor (or only your primary monitor when configured) with a borderless topmost overlay. Custom images/GIFs and looping `.mp4` / `.webm` videos fall back automatically to solid near-black if missing, unreadable, oversized, or corrupt (with a tray and HUD warning), and a capture-excluded (`WDA_EXCLUDEFROMCAPTURE`) top pill stays visible only to you to restore on double-click.

#### OBS Privacy Scene

When streaming or recording with OBS Studio, `obs.privacy.off`, `obs.privacy.on`, and `obs.privacy.toggle` connect over local loopback WebSocket v5 (`ws://127.0.0.1:4455` by default) to switch OBS to your configured **Privacy Scene** while remembering your prior scene to switch back cleanly—leaving your own monitor clear without blocking your view. Settings live in `%LocalAppData%\DeviceControl\obs.json` (`Settings → Appearance → OBS Scene...`), with any OBS WebSocket password stored encrypted for your Windows user account via DPAPI (`CryptProtectData`). Remote non-loopback hosts are rejected by design.

#### Launches & Audio Cues

- **Launches:** Executes `.exe` files directly (`UseShellExecute=false`) with verbatim argument lists, runs `.ps1` scripts in a visible console via pinned `C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile -ExecutionPolicy Bypass -File`, and opens documents or folders through the Windows shell (`UseShellExecute=true`, no arguments). `.bat` and `.cmd` scripts are refused.
- **Audio cues:** Plays `.wav` files directly through `winmm.dll` `PlaySound` and `.mp3`, `.m4a`, `.aac`, `.wma`, and `.flac` files through built-in Windows `MediaPlayer` in the user session, always stopping prior playback first so cues never overlap.

#### Privilege Split, Self-Check & Local Diagnostics

Everyday actions—Raw Input hotkeys/mouse buttons, XInput gamepad and MIDI listeners, Mic mute, Bluetooth radio toggle, Privacy Curtain, OBS Privacy Scene & Virtual Camera WebSocket control (`ws://127.0.0.1:4455`), launches, audio cues, and the Settings UI—run under your standard unprivileged user account without UAC prompts. Only hardware device disable/enable (`camera`, PnP virtual cameras, `wifi`, `ethernet`) and tamper-resistant recovery run inside `DeviceControlService` (`LocalSystem` in Session 0).

The **Service & Setup** tab includes an on-demand read-only **Diagnostics & Self-Check** runner (`ServiceSelfCheckRunner`) verifying config validity, Windows service status, named-pipe IPC reachability and protocol match, install script/directory posture, and hardware visibility without altering system state. The **Logs** tab reads local JSONL files and exports local sanitized diagnostic `.zip` bundles (redacting launch arguments and scrubbing `%USERPROFILE%` paths across config and exported logs) without sending any data off your machine (see [docs/trust-model.md](docs/trust-model.md)).

---

### CLI Options

`DeviceControl.App.Windows.exe` supports the following command-line flags:

| Flag | Behavior | Exit Codes |
|---|---|---|
| `--config <path>` (or `--config=<path>`) | Run the tray app against an explicit JSON configuration file instead of `%LocalAppData%\DeviceControl\config.json` (or `data\config.json` in portable mode). | `0` normal exit, `1` startup error |
| `--portable` | Start in service-less portable mode (also activated automatically when `portable.flag` exists beside the executable), storing settings, theme, OBS config, and logs in `data\` beside the executable and disabling registry logon autostart writes. Camera/WiFi/Ethernet actions require the installed service. | `0` normal exit, `1` startup error |
| `--restore` | One-shot restore command: connects to `DeviceControlService` over IPC, triggers `restore` for all recorded mechanisms/devices, and exits without creating a tray icon. | `0` fully restored, `1` service answered with partial/failed/incomplete restore, `2` service unavailable or timed out |
| `--shutdown` | Signals a running tray instance in the current user session to exit cleanly (performing its clean-exit restore) and waits up to 5 s. | `0` clean shutdown, `1` timed out waiting for exit, `2` no running instance found |

---

### Repository Map

```text
DeviceControl.sln                 Solution file (Core, Shared.Windows, App.Windows, Service.Windows, tests)
Directory.Build.props             Shared compiler settings (nullable, warnings-as-errors, deterministic)
global.json                       Pinned .NET 10 SDK version (10.0.403)
config/sample.json                Reference v1 config covering all built-in, launch, and audio actions
src/
  Core/                           Cross-platform .NET Core engine: Actions, Audio, Config, Devices, Hotkeys,
                                  Ipc, Logging, Models, Panic, Recovery, State, Status (net10.0)
  Shared.Windows/                 Shared Windows radio & SetupAPI/CfgMgr32 interop (net10.0-windows10.0.19041.0)
  App.Windows/                    User-session tray app: Actions, D3D11/WGC Curtain & Share Mirror, Raw Input/
                                  XInput/MIDI triggers, NamedPipe Ipc client, ShellTrayIcon, Recovery reporter,
                                  Startup, Status, 7-tab WinForms Settings UI & Self-Check
  Service.Windows/                Session 0 LocalSystem service (raw Win32 SCM, OutputType=Exe): Actions
                                  (Camera/Virtual Camera, Network, PnputilRunner), Hosting, NamedPipe Ipc server,
                                  Logging, Windows Recovery adapters
tests/
  Core.Tests/                     xUnit v2 cross-platform unit tests for Core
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
