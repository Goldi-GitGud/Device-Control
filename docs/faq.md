# Frequently Asked Questions (FAQ)

## SmartScreen, Antivirus, and UAC

### Why do Windows SmartScreen or Windows Defender / AV tools warn about Device Control?
Locally built binaries—and unsigned release builds under the `M5-4` signing posture—do not carry a commercial Authenticode signature, so Windows SmartScreen may show *"Windows protected your PC"*. In addition, Device Control uses a global Raw Input keyboard listener, registers a `LocalSystem` Windows service, and disables/enables hardware devices, which heuristic AV engines sometimes scrutinize.

- **If you built from source:** Inspect the source you compiled in `Release` mode before choosing **More info → Run anyway** (or adding a local exclusion if desired).
- **If using a release package:** Verify the download's SHA-256 checksum against the published `SHA256SUMS.txt` before running it (see `docs/release.md` once published in `M5-3` / `M5-4`).

### Why does installing, repairing, or uninstalling trigger a UAC prompt? Do hotkeys need admin rights?
- **Normal day-to-day use requires NO administrator rights and triggers NO UAC prompts.** The tray app, Raw Input hotkeys, Mic software mute, Bluetooth radio toggle, Fullscreen Privacy Curtain (`screen.*`), `.exe`/`.ps1`/document launches, `.wav` playback, and Settings window all run as your standard user account.
- **UAC is only required for `DeviceControlService` installation, repair, and removal** (`tools\install\install-service.ps1`, `uninstall-service.ps1`, or the **Repair** / **Uninstall** buttons in `Settings → Service & Setup`). Those operations write to `%ProgramFiles%\DeviceControl`, harden `%ProgramData%\DeviceControl` ACLs, and register the Session 0 `LocalSystem` service needed for camera/network PnP control and crash/boot recovery. The app never attempts to bypass UAC.

---

## Status, Readback, and Hardware Behavior

### Why does `Status` start as `Unknown` instead of `Off` or `On`, and what does `Partial` mean?
Device Control **never guesses hardware state from intent** (`ActionStatusTracker`).
- At tray startup—and whenever an action fails, times out, or returns an unreadable state—a device family stays **`Unknown`** (or remains **`On`** if readback proved it is still active). It only transitions to **`Off`** or **`On`** after post-action readback confirms the real OS state.
- **`Partial`** means some targets in a multi-item operation succeeded and verified while one or more failed or timed out (for example, 1 of 2 microphones failed readback, or 4 of 5 families in `panic.all` succeeded while 1 failed). Check the tray notification or the **Status** tab for exact per-item detail.

### Why might Bluetooth, Camera, or WiFi refuse to disable (or fail to re-enable)?
- **Bluetooth (`radio-state`):** `BluetoothActionHandler` uses WinRT `Windows.Devices.Radios` and intentionally refuses to write to a radio whose state is hardware/policy `Disabled` or `Unknown` (such as a physical airplane-mode switch, BIOS lock, or MDM policy).
- **Camera / WiFi / Ethernet (`device-disable`):** The service runs `System32\pnputil.exe` and polls `CfgMgr32` (`CM_Get_DevNode_Status`) for up to **4 s** (camera) or **5 s** (network PnP, plus **5 s** link/route/DNS check on enable). If a driver rejects disable, requires a reboot, hangs past the wait window, or is locked by policy/hardware, Device Control reports `Failed` or `Partial` honestly instead of claiming success.
- **Note on Microphones:** Microphones use Core Audio software endpoint mute (`endpoint-mute`) rather than PnP hardware device disable because Windows testing proved PnP capture device disable does not reliably stop active applications from recording audio.

---

## Global Hotkeys & Fullscreen Games

### Do global hotkeys work inside fullscreen games? What are the limits?
Device Control captures triggers with **Win32 Raw Input** (`RegisterRawInputDevices`), not `RegisterHotKey`. In M0-9 host testing (`Prey`), `RegisterHotKey` failed mid-game while Raw Input captured `Ctrl+Alt+K` reliably.

Important limits to keep in mind:
- **Borderless vs. exclusive fullscreen vs. elevated / anti-cheat games:** Borderless windowed and standard exclusive fullscreen games typically deliver Raw Input to the tray app. However, games running **as Administrator** (UIPI/elevation mismatch) or games with strict **kernel anti-cheat / exclusive raw-input hooks** may prevent an unprivileged user-session app from receiving keys. Device Control intentionally does not use `WH_KEYBOARD_LL` hooks to avoid AV heuristic issues.
- **Games still see the key:** Raw Input observes keystrokes passively without swallowing them for the foreground app, so avoid combos the game itself binds (for example, `F10` in *Prey*).
- **Why are combos like `Win+D` blocked?** Every configured combo (and live draft in the `Shortcuts` tab) is probed via `RegisterHotKey` (`Win32HotkeyConflictChecker`). Combos already reserved by Windows (like `Win+D`, `Win+L`) or another running app fail registration with `ERROR_HOTKEY_ALREADY_REGISTERED` and are shown as **"Blocked — hotkey already in use by Windows or another app"** so you cannot bind a conflicting system shortcut.
- **Required format:** Keyboard shortcuts must include at least one modifier (`Ctrl`, `Alt`, `Shift`, `Win`) or use an `F13`–`F24` key; mouse side/middle buttons (`MouseX1`, `MouseX2`, `MouseMiddle`) work standalone or with keyboard modifiers; and XInput gamepad triggers (`GamepadA`–`GamepadRight`, `GamepadLBRB`, `GamepadBackStart`, `GamepadL3R3`) plus MIDI triggers (`MidiNote0`–`MidiNote127`, `MidiCC0`–`MidiCC127`) are standalone triggers without keyboard modifiers. Bare typing keys are rejected.

### Can I trigger actions with mouse side buttons, a gamepad, or a MIDI controller?
Yes. In `Settings → Shortcuts`, you can either click **Record** and press a side/middle mouse button (`MouseX1`, `MouseX2`, `MouseMiddle`), controller button, or MIDI pad/note/CC, or type the trigger name directly (for example `Ctrl+MouseX1`, `GamepadLBRB`, `MidiNote60`, or `MidiCC64`). When no gamepad or MIDI bindings are configured, Device Control keeps those background listeners turned off so zero polling or MIDI port opening occurs.

---

## Network Lockdown & Crash / Reboot Recovery

### What happens if Lockdown (`panic.all`) includes WiFi or Ethernet?
Including `wifi` or `ethernet` in `Settings → Lockdown` (`settings.panic.includes`) displays a warning because triggering Lockdown (`panic.all`) will drop active network connections (never trigger network cuts over an active RDP session). Device Control enforces two safeguards:
1. It **never** disables both WiFi and Ethernet inside a single `wifi.off` or `ethernet.off` operation.
2. If disabling one family cuts the machine's **only** active network adapter, the service logs `network.sole_connection_cut`, surfaces a sole-connection warning in the result, and still performs the recorded cut so Lockdown is never blocked and automatic recovery stays guaranteed.

### Can I create custom Lockdown Profiles for specific scenarios (such as Meeting Privacy)?
Yes. Under `Settings → Lockdown`, you can add up to 32 named **Profiles** (`profile.<slug>`), each selecting any combination of **Mic**, **Camera**, **Bluetooth**, **WiFi**, **Ethernet**, **Privacy Curtain**, and **OBS Privacy Scene** (for example, clicking **Add Meeting Privacy Preset** creates a profile that cuts Mic + Camera + Privacy Curtain without touching WiFi/Ethernet). Profiles can be launched directly from `Tray → Profiles` or bound to any hotkey in `Settings → Shortcuts`.

### Can I run Device Control in Portable Mode without installing the Windows service?
Yes. Pass `--portable` to `DeviceControl.App.Windows.exe` or create an empty `portable.flag` file next to the executable:
- **Local `data\` folder:** `config.json`, `theme.json`, `obs.json`, and `logs\` are stored in `data\` next to `DeviceControl.App.Windows.exe`, and logon autostart writes are disabled so no Windows registry startup entries are modified.
- **What works locally:** Microphone mute (`mic.*`), Bluetooth toggle (`bluetooth.*`), Privacy Curtain (`screen.*`), OBS Privacy Scene (`obs.privacy.*`), launches, audio cues, and custom profiles targeting those local actions work normally, with automatic clean-exit and **End Lockdown / Restore All** restoration for locally cut Microphone, Bluetooth, and Privacy Curtain state.
- **What still needs the service:** Camera (`camera.*`), PnP virtual camera drivers (`vcam.*`), WiFi (`wifi.*`), and Ethernet (`ethernet.*`) require Session 0 `LocalSystem` privileges via `DeviceControlService`, so invoking them in portable mode immediately returns a clear message explaining that the installed Windows service is required. (When OBS Studio is running, `vcam.*` still stops/starts OBS Virtual Camera locally over WebSocket in portable mode.)

### How does Virtual Camera Kill (`vcam.*`) differ from Camera (`camera.*`)?
`vcam.off`, `vcam.on`, and `vcam.toggle` target virtual cameras **without** disabling physical USB or integrated webcams. When OBS Studio is running with WebSocket Server enabled, Device Control stops or starts OBS Virtual Camera directly over local loopback WebSocket v5 (and restarts it if Device Control stopped it during the session). In parallel, `DeviceControlService` disables or re-enables detected kernel/PnP virtual camera drivers (such as DroidCam, ManyCam, Iriun, NVIDIA Broadcast, Snap Camera, Camo, and XSplit VCam) with `state.json` crash/reboot recovery. Physical `camera.off` disables both physical and PnP virtual cameras.

### How does crash, watchdog, reboot recovery, and per-family stay-off persistence work?
By default, **hardware-off never persists across exit, a crash, or reboot**:
- **Optional per-family persistence (`Settings → Hardware`):** If you want a specific family (`Mic`, `Camera`, or `Bluetooth`—or opt-in `WiFi`/`Ethernet`, though network adapters default off to avoid locking connectivity) to stay off when you exit the app or restart Windows, check **Keep off on clean exit** or **Keep off after crash / reboot**. When active cuts remain persisted between sessions, the tray shield stays red with a `"Persisted OFF: ..."` status line.
- **Clean exit vs manual override (`--restore`):** Exiting normally respects per-family clean-exit persistence flags and clears only non-persisted entries. Clicking **End Lockdown / Restore all** (tray menu or `Status` tab), triggering `panic.restore`, or running `DeviceControl.App.Windows.exe --restore` always forces restoration of *all* recorded devices and persisted entries.
- **App crash or process kill (PID-exit + Watchdog):** `DeviceControlService` watches the connected tray app's OS process handle, so if the tray process crashes or is force-killed, every non-persisted change restores within **< 1 s**. As a fallback if the tray freezes without exiting, the tray app sends an IPC heartbeat every **10 s**; if heartbeats stop for **60 s** (checked on a **5 s** poll loop), the service watchdog restores non-persisted entries in `state.json` (retrying any failed/skipped entry every **30 s**).
- **Reboot or service restart (Boot grace):** On startup, `DeviceControlService` waits a **120 s** boot grace window for the tray app to reconnect. If no heartbeat arrives, it restores all non-persisted entries regardless of prior session and clears any completed records from `state.json`.

### Can I target one specific microphone, camera, virtual camera, or network adapter instead of all devices in a family?
Yes. Open `Settings → Hardware` to choose a per-family target device (leaving `"All matching devices (auto)"` preserves default family-wide control), or pick a trigger-specific override in `Settings → Shortcuts` (for example targeting `obs-virtualcam` or one specific USB camera ID). The Windows service matches selectors strictly against freshly enumerated devices in that family and fails closed if the target is missing rather than passing arbitrary strings to system tools.

---

## Launch Actions, Themes, and Uninstalling

### How do `.ps1` script launch actions work, and why are `.bat`/`.cmd` blocked?
- **`.ps1` scripts** are launched directly via `UseShellExecute = false` using the pinned system host `C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe` with `-NoProfile -ExecutionPolicy Bypass -File "<script.ps1>"` followed by your configured `arguments`, with a **visible console window** (`CreateNoWindow = false`) and working directory set to the script's folder.
- **`.bat` and `.cmd` files** (including trailing-dot/space tricks such as `script.bat.`) are explicitly rejected by `LaunchActionHandler` to avoid `cmd.exe` shell string execution.
- **Documents and folders** are opened via `UseShellExecute = true` and do not accept `arguments` (only `.exe` and `.ps1` targets accept arguments).

### How do Dark Mode, custom `theme.json` themes, and the custom Privacy Curtain media work?
Open `Settings → Appearance` to choose **System** (native WinForms colors), **Light**, **Dark** (modern dark palette with Windows 10/11 dark title bar via `DwmSetWindowAttribute`), or **Custom**. Customizations—including all palette hex colors (`Background`, `Surface`, `Card`, `InputBackground`, `Text`, `MutedText`, `Accent`, `AccentText`, `Border`, `WarningBackground`, `WarningText`, `ErrorBackground`, `ErrorText`), optional `FontFamily` / `FontSize` (`8`–`20` pt), Privacy Curtain background (`CurtainImagePath`, `CurtainImageScaleMode`: `Fit` / `Stretch` / `Center` for `.png`, `.jpg`, `.jpeg`, `.bmp`, animated `.gif`, or looping `.mp4` / `.webm` videos up to 250 MB, optional `CurtainVideoPlayAudio` via the **Video sound** checkbox, muted by default), and the preferred **Share Mirror** monitor (`ShareMirrorMonitorDeviceName`)—are saved to `%LocalAppData%\DeviceControl\theme.json`. The solid near-black curtain is both the default and the automatic fallback if configured media is missing, unreadable, or unsupported (with a tray and HUD warning).

### Does Privacy Curtain let me keep viewing my screen while hiding it from Discord, Zoom, Teams, or OBS viewers? How does Share Mirror work?
Yes—using **Share Mirror** (`Tray → Open Share Mirror` or `Settings → Appearance → Share Mirror`), or **OBS Privacy Scene** when using OBS Studio:
- **Viewer-only Privacy Curtain with Share Mirror:** Windows Graphics Capture (`WGC`) captures your selected physical monitor into an opaque, capture-friendly Direct3D11 window (`Device Control — Share Mirror`) without `WDA_EXCLUDEFROMCAPTURE` or DLL injection. Instead of sharing your raw desktop directly in Discord/Zoom/Teams/OBS, share the **Share Mirror** window—while active, triggering **Privacy Curtain** (`screen.*`) swaps what viewers see in the Share Mirror to black, your custom image/GIF, or your looping `.mp4`/`.webm` video while your real monitor stays unobstructed.
- **Fullscreen Privacy Curtain without Share Mirror:** When Share Mirror is closed, activating Privacy Curtain places borderless topmost overlays across target monitors (covering both your local screen and display/screen shares; the small restore HUD pill uses `WDA_EXCLUDEFROMCAPTURE` so only you see it). Note that direct single-window captures of other apps are unaffected unless sharing via **Share Mirror**.

### How can OBS viewers see a Privacy Scene without covering my own screen?
Enable **Tools → WebSocket Server Settings** in OBS Studio, configure host (`127.0.0.1`), port (`4455`), Privacy Scene name, and optional password under `Settings → Appearance → OBS Scene...`, and bind a shortcut to `obs.privacy.toggle` (or `obs.privacy.off` / `obs.privacy.on`). Device Control connects over local loopback WebSocket v5 (`obs.json`, password DPAPI-encrypted for your Windows user), switches OBS to your Privacy Scene and restores your prior scene on toggle, and keeps your local display completely unobstructed.

### How do I uninstall safely without losing `state.json` recovery protection?
1. **Restore first:** Before uninstalling, make sure all devices are restored (tray **End Lockdown / Restore all**, clean app exit, or `DeviceControl.App.Windows.exe --restore`) so `%ProgramData%\DeviceControl\state\state.json` is cleared.
2. **Safety guard:** `tools\install\uninstall-service.ps1` (and **Uninstall** in `Settings → Service & Setup`) refuses to stop or delete `DeviceControlService` (exit code `2`) while `state.json` still exists unless `-Force` is passed, preventing you from accidentally leaving a camera or network adapter disabled with no recovery record.
3. **Preserved data by default:** Uninstalling removes the service registration, `%ProgramFiles%\DeviceControl\service`, `%ProgramFiles%\DeviceControl\install`, and the empty `%ProgramFiles%\DeviceControl` parent folder, while **keeping** `%ProgramData%\DeviceControl` (logs and state) unless `-RemoveData` is explicitly passed.
