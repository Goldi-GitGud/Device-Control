Device Control - Installation, Upgrade, and Uninstall Guide
==============================================================

1. Package Contents
-------------------
  app\       Self-contained win-x64 tray & Settings application
  service\   Self-contained win-x64 LocalSystem recovery service
  install\   Service install/uninstall scripts (staged to Program Files)
  config\    Sample configuration (sample.json)
  install.ps1
  uninstall.ps1
  README-INSTALL.txt
  LICENSE

2. Prerequisites
----------------
- 64-bit Windows 10 (2004 / build 19041 or newer) or Windows 11 (64-bit)
- Administrator privileges (elevated 64-bit Windows PowerShell)
- No separate .NET runtime or SDK installation is required.

3. Verifying Package Integrity (Recommended)
---------------------------------------------
If you received SHA256SUMS.txt alongside the release archive, verify hashes
from PowerShell before extracting or running, then unblock the verified zip so
extracted files do not retain the browser Mark-of-the-Web tag:

  Get-FileHash -Algorithm SHA256 .\DeviceControl-v1.5.0-win-x64.zip
  Unblock-File .\DeviceControl-v1.5.0-win-x64.zip

4. Clean Install (Elevated 64-bit PowerShell)
---------------------------------------------
Extract the zip archive to a local folder, open an elevated (Run as
administrator) 64-bit PowerShell window, change into the extracted folder,
and run:

  powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1

Optional switches:
  -EnableAutostart   Registers HKCU\Software\Microsoft\Windows\CurrentVersion\Run
                     (value "DeviceControl") if absent or already owned by
                     DeviceControl.App.Windows.exe.
  -NoStartMenu       Skips creating the All Users Start Menu shortcut.
  -NoLaunch          Installs without starting the tray app immediately.
  -Version <semver>  Records the version string in Windows Installed Apps.

What install.ps1 does:
- Copies the tray app to %ProgramFiles%\DeviceControl\app\ with admin-only write ACLs.
- Installs and starts DeviceControlService (LocalSystem, Automatic) under
  %ProgramFiles%\DeviceControl\service\ and sets hardened ACLs on
  %ProgramData%\DeviceControl\{logs,state}.
- Stages admin-owned maintenance scripts under %ProgramFiles%\DeviceControl\install\.
- Registers Device Control in Windows Installed Apps / Add or Remove Programs.

5. Upgrading an Existing Installation
-------------------------------------
Run install.ps1 from the new release package in an elevated 64-bit PowerShell:

  powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1

During an upgrade:
- Any running tray app is asked to shut down cleanly via --shutdown so active
  hardware cuts are restored before binaries are replaced.
- Existing user configuration (%LocalAppData%\DeviceControl\config.json) and
  theme (%LocalAppData%\DeviceControl\theme.json) are preserved untouched.
- DeviceControlService is stopped, updated, re-secured, and restarted.

6. Uninstalling
---------------
You can uninstall Device Control from Windows Settings -> Apps -> Installed Apps
(or Control Panel -> Programs and Features), or by running uninstall.ps1 in an
elevated 64-bit PowerShell:

  powershell -NoProfile -ExecutionPolicy Bypass -File .\uninstall.ps1

Optional switches:
  -Force            Proceed even if %ProgramData%\DeviceControl\state\state.json
                    is present (normally refused with exit code 2 to protect
                    hardware restore records).
  -RemoveData       Also delete %ProgramData%\DeviceControl (service logs and
                    state.json).
  -RemoveUserData   Also delete %LocalAppData%\DeviceControl (config.json,
                    theme.json, and tray logs). By default user config is kept.

What uninstall.ps1 does:
- Signals any running tray app with --shutdown so hardware cuts restore cleanly.
- Stops and deletes DeviceControlService (refusing if state.json exists without -Force).
- Removes the Start Menu shortcut, Uninstall registry entry, and owned HKCU Run entry.
- Removes %ProgramFiles%\DeviceControl\app\, install\, service\, and the parent
  folder if empty.
