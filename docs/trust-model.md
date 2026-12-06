# Trust Model & Security Boundaries

Device Control is designed with least privilege and explicit, verifiable boundaries between the user session and the privileged recovery service. This document describes what the implementation enforces—and what it explicitly does **not** protect against.

---

## 1. Two-Process Architecture

| Component | Identity & Session | Responsibilities |
|---|---|---|
| **`DeviceControl.App.Windows`** | Unprivileged interactive user (user session) | Raw Input global hotkeys & mouse side buttons, optional XInput gamepad & WinMM MIDI listeners, Mic software audio mute + 2 s off-state guard (all or targeted endpoint), Bluetooth WinRT radio toggle, D3D11 Privacy Curtain (`.png`/`.jpg`/`.bmp`/`.gif`/`.mp4`/`.webm`) & WGC Share Mirror window, local OBS WebSocket v5 Privacy Scene & Virtual Camera control (`obs.privacy.*`, `vcam.*`), Lockdown (`panic.all`) & Profile (`profile.*`) orchestration, `.exe` / `.ps1` / shell launches, `.wav`/`.mp3`/`.m4a`/`.aac`/`.wma`/`.flac` audio cues, 7-tab WinForms Settings UI, `%LocalAppData%\DeviceControl` (or `data\` in portable mode) config/theme/obs/logs, IPC v4 client & 10 s heartbeat. |
| **`DeviceControlService`** (`DeviceControl.Service.Windows`) | `NT AUTHORITY\SYSTEM` (`LocalSystem`) in Session 0 (`Service-0x0-3e7$`) | Raw Win32 SCM headless host (no UI, no audio cut path), named-pipe IPC v4 server, `Camera` (including PnP virtual cameras) & `WiFi`/`Ethernet` hardware device disable/enable (strictly matched against enumerated family devices) via `pnputil.exe` + `CfgMgr32`, atomic `%ProgramData%\DeviceControl\state\state.json` (schema v2 with automatic v1-in-memory migration), and guaranteed crash restore (sub-second PID-exit monitor + 60 s watchdog + 120 s boot grace) across devices and mechanisms respecting optional per-family persistence flags and manual force-restore overrides. |

Running the tray app unprivileged keeps everyday hotkey handling, UI rendering, audio playback, and user-configured program launches completely out of Session 0 and free of elevation. Only operations that Windows restricts to `SYSTEM`/Administrator—PnP device disable/enable (`camera`, `wifi`, `ethernet`) and tamper-resistant boot/crash recovery—live in `DeviceControlService`.

### Optional Portable / Service-Less Mode (`--portable` or `portable.flag`)
When launched with `--portable` or with a `portable.flag` file next to `DeviceControl.App.Windows.exe`, Device Control stays strictly unprivileged in the user session without installing or contacting `DeviceControlService`:
- **Self-contained storage:** Settings, themes, OBS configuration (`obs.json` DPAPI-encrypted for the current user), and logs live in `data\` beside the executable, and HKCU logon autostart registration is disabled.
- **Service actions refused without elevation:** Because `DeviceControlService` is not running, `camera.*`, `wifi.*`, and `ethernet.*` fail closed immediately (`PortableServiceRequiredHandler`) rather than prompting UAC on each hotkey (`vcam.*` can still toggle OBS Virtual Camera locally over loopback WebSocket when OBS is running); user-session features (Microphone mute, Bluetooth radio toggle, Privacy Curtain, OBS Privacy Scene, audio cues, launches, and local profiles) remain available with clean-exit and **End Lockdown / Restore All** local restoration for mic, Bluetooth, Privacy Curtain, and OBS Virtual Camera stops.

---

## 2. What Device Control Protects Against / Controls Tightly

### A. Remote and Cross-Session IPC Callers
Implemented in `src/Service.Windows/Ipc/IpcPipeSecurity.cs`, `IpcServerWorker.cs`, `PipeCallerResolver.cs`, and `src/App.Windows/Ipc/IpcClient.cs`:

- **Protected, inheritance-free pipe DACL (`IpcPipeSecurity`):** At `CreateNamedPipe` creation time (closing any race window before `ConnectNamedPipe`), the pipe receives the SDDL `D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;IU)`:
  - `D:P` disables DACL inheritance so parent container changes cannot widen access.
  - `SY` (`NT AUTHORITY\SYSTEM`) and `BA` (`BUILTIN\Administrators`) get `GA` (Generic All).
  - `IU` (`NT AUTHORITY\INTERACTIVE`, `S-1-5-4`) gets `GRGW` (Generic Read + Generic Write). `BUILTIN\Users` is deliberately excluded because it includes network and batch logons.
- **Remote clients and pipe squatting blocked (`IpcServerWorker`):**
  - Pipe mode includes `PIPE_REJECT_REMOTE_CLIENTS`.
  - The initial listening pipe instance uses `FILE_FLAG_FIRST_PIPE_INSTANCE`, so if another process tries to squat the pipe name before service startup, the service fails start loudly instead of silently sharing the name.
  - Bounded concurrency (`MaxConcurrentConnections = 4`, `nMaxInstances = 5`) prevents a single persistent or stalled client (such as the tray heartbeat loop) from starving `--restore` or parallel device actions.
- **Per-connection and per-request caller verification (`PipeCallerResolver`):**
  - Resolves client PID via `GetNamedPipeClientProcessId`, opens the process with `PROCESS_QUERY_LIMITED_INFORMATION` and its token, extracts the user SID, checks `S-1-5-4` (`INTERACTIVE`) membership via `DuplicateTokenEx` + `CheckTokenMembership`, and records the Windows session ID via `ProcessIdToSessionId`.
  - Identity is re-verified on **every request** and must match the opening connection's PID, user SID, and `INTERACTIVE` membership. It fails closed: if the process or token cannot be read, the connection is dropped and logged.
- **Client-side pipe verification (`IpcClient`):**
  - Connects with `TokenImpersonationLevel.Identification` so the client never delegates impersonation rights to the server.
  - Verifies that the connected pipe handle is owned by `NT AUTHORITY\SYSTEM` or `BUILTIN\Administrators` (`IsPrivilegedServerSid`) before sending any frame.

### B. Confined Service Actions & Tamper-Resistant State
Implemented in `src/Core/Ipc/IpcOperations.cs`, `src/Service.Windows/Ipc/IpcRequestRouter.cs`, `src/Service.Windows/Actions/`, and `tools/install/service-install-common.ps1`:

- **Closed IPC v4 allowlist:** Only 6 operation names are permitted (`status`, `heartbeat`, `restore`, `reset` [reserved; returns `Unavailable`], `record`, `action`), framed with a hard maximum message size (`IpcProtocol.MaxFrameBytes`), strict JSON decoding, explicit `CleanExit` vs `ManualForceAll` restore modes, per-entry persistence metadata, and correlation-ID checks.
- **Strict enumerated target matching — never passed to shell or tools:** Clients send semantic action IDs (`camera.off`, `vcam.off`, `wifi.toggle`, etc.), a lowercase trigger token, and an optional opaque `TargetDevice` selector string (`<= 512` chars). The service **never** passes client strings to `pnputil.exe` or PowerShell: it freshly enumerates devices/adapters inside the requested family via SetupAPI/IP Helper, requires an exact instance ID/GUID or unambiguous description match inside that family (failing closed if absent or ambiguous), and passes only the OS-enumerated `InstanceId` to pinned `System32\pnputil.exe`.
- **Viewer-only Privacy Curtain without injection:** `Share Mirror` uses in-box Windows Graphics Capture (`WGC`) + Direct3D11 inside the unprivileged app process and never injects DLLs or sets `WH_*` hooks into Discord, Zoom, Teams, or OBS. Only the fullscreen restore HUD pill sets `WDA_EXCLUDEFROMCAPTURE`—never the Share Mirror window itself.
- **Pinned system tool path:** Service-side `pnputil.exe` calls pin `Path.Combine(Environment.SystemDirectory, "pnputil.exe")` (`System32\pnputil.exe`) with `UseShellExecute = false`—never resolving `pnputil` from `PATH` or invoking a shell.
- **Hardened `%ProgramData%\DeviceControl` ACL:** The install scripts apply `icacls /inheritance:r` granting `SYSTEM` and `BUILTIN\Administrators` `FullControl` and `BUILTIN\Users` read-only (`RX`), preventing unprivileged users from modifying or forging `state\state.json`.
- **Record-before-change invariant:** `CameraDeviceActionHandler` and `NetworkDeviceActionHandler` persist prior device entries to `state.json` atomically *before* calling `pnputil.exe`. If `state.json` cannot be written, the hardware change is refused.

### C. Safe Elevated Maintenance from the Settings UI
Implemented in `src/App.Windows/Ui/FirstRun/ServiceScriptLauncher.cs` (`WindowsPathSecurityChecker`, `ServiceScriptValidator`, `WindowsElevatedProcessLauncher`):

- **Strict operation & path allowlist:** From the `Service & Setup` tab, the UI can only launch two pre-defined maintenance commands:
  - `Repair`: `install-service.ps1 -RepairInstalled`
  - `Uninstall`: `uninstall-service.ps1`
- **Trusted directory & path rules:** Scripts must be fully qualified local paths directly inside `%ProgramFiles%\DeviceControl\install\`—never under user-writable roots (`%USERPROFILE%`, `%LOCALAPPDATA%`, `%APPDATA%`, `%TEMP%`, `%PUBLIC%`), UNC/device paths, or paths containing `..` traversal segments.
- **Reparse-point, owner, and ACE checks (`WindowsPathSecurityChecker`):** Before triggering a standard Windows UAC prompt (`UseShellExecute = true`, `Verb = "runas"`) with pinned `System32\WindowsPowerShell\v1.0\powershell.exe`, the validator verifies that the trusted scripts directory, its parent directory (below `%ProgramFiles%`), and the script file:
  1. Are **not** NTFS reparse points / symlinks / junctions.
  2. Are owned by a privileged SID (`NT AUTHORITY\SYSTEM`, `BUILTIN\Administrators`, or `NT SERVICE\TrustedInstaller`).
  3. Grant **no** `Allow` write, append, create, delete, `ChangePermissions`, or `TakeOwnership` rights to non-admin principals (`BUILTIN\Users`, `Everyone`, `NT AUTHORITY\Authenticated Users`, `NT AUTHORITY\INTERACTIVE`).

### D. Local-Only Logging & Sanitized Diagnostic Export
Implemented in `src/Core/Logging/`, `src/App.Windows/Ui/Logs/LocalLogExporter.cs`:

- **Local-first network posture:** Device Control has no telemetry, no cloud sync, no auto-updater, and no inbound network listeners. The optional OBS Privacy Scene feature (`obs.privacy.*`) connects strictly to loopback OBS WebSocket v5 (`127.0.0.1`, `localhost`, or `::1` only) and encrypts any saved password with Windows DPAPI for the current user in `%LocalAppData%\DeviceControl\obs.json`.
- **Sanitized export bundle:** Exporting diagnostics from the `Logs` tab writes a local `.zip` or folder to a path you choose. Inside `config-sanitized.json`, `Launch` action `arguments` are replaced with `["<redacted>"]`, and exported `config-sanitized.json`, `app-logs/`, and `service-logs/` scrub user profile paths (`<Drive>:\Users\<name>` and `%USERPROFILE%`, including JSON-escaped paths) line-by-line during export. (Always review custom log entries before sharing a bundle publicly.)

---

## 3. What Device Control Does NOT Protect Against (Explicit Limits)

1. **Same-user malicious processes calling the IPC pipe (`D8`):**
   Any process running in the interactive user's session under the same user account holds the `INTERACTIVE` (`S-1-5-4`) logon SID and passes the named-pipe DACL. Such a process can connect to the pipe and invoke the allowlisted semantic operations (`action`, `record`, `restore`, etc.)—for example, toggling your camera or mic via IPC, or creating an extra pipe instance after startup (because `GENERIC_WRITE` includes `FILE_CREATE_PIPE_INSTANCE`, noted in `IpcPipeSecurity.cs`). Device Control limits this blast radius by never accepting arbitrary targets, paths, or commands over IPC, and by logging every caller's PID, SID, and session ID.

2. **Compromised Administrator or kernel-level malware:**
   If an attacker already holds local `Administrator` or kernel privileges on the machine, they can stop or alter `DeviceControlService`, overwrite binaries or `state.json`, or re-enable hardware devices and unmute audio endpoints directly. Device Control protects against accidental leakage and standard-user boundary crossings, not against an elevated or kernel-resident adversary.

3. **Unsigned binaries & SmartScreen / AV friction (`M5-4`):**
   Under the `M5-4` ship-unsigned posture (and when building locally from source), Windows SmartScreen ("Windows protected your PC") and antivirus heuristics may flag the executables, service registration, or Raw Input listener. Always verify release `SHA256SUMS.txt` hashes (once published) or build directly from source.

4. **Arbitrary user-configured Launch targets:**
   `LaunchActionHandler` runs whatever `.exe`, `.ps1`, or shell document/folder you configure in `config.json` (or the `Shortcuts` tab) using your interactive user session privileges. While `.bat`/`.cmd` scripts and ambiguous trailing-dot filenames are rejected, a malicious `.exe` or `.ps1` added to your own config will execute as your user account.

5. **Hardware-locked switches, stubborn drivers, and hot-plug/unplug edge cases:**
   - Radios or devices locked in `Disabled` or `Unknown` by a physical kill switch, laptop Fn key, BIOS/UEFI setting, or Group Policy cannot be turned on or off by OS APIs.
   - Drivers that refuse `pnputil` disable or hang beyond the bounded verification window report `Failed` or `Partial` rather than faking `Off`.
   - If a disabled USB camera or adapter is physically unplugged before restore runs, `RestoreEngine` treats the missing device as `Skipped` (vanished) and clears its `state.json` entry because an absent device cannot be re-enabled.
   - The 2-second microphone off-state guard runs inside `DeviceControl.App.Windows`; if the tray app is exited or crashed while a microphone is hot-plugged, the new microphone will not be auto-muted until the tray app runs again.
