# Release Guide & Signing Decision

This document records the **Device Control** code-signing decision (`M5-4`), user verification instructions for unsigned releases, and the `v1.0.0` release checklist (`M5-6`).

---

## 1. Code-Signing Decision (`M5-4`)

- **Decision:** **Ship unsigned for `v1.0.0`** (Authenticode signing deferred post-v1).
- **Recorded:** 2026-11-25 (Owner decision).
- **License & Distribution:** Free, [MIT-licensed](../LICENSE) open-source software with zero third-party NuGet dependencies.

### Rationale

1. Device Control is a free, open-source Windows utility built solely on .NET 10 and the Windows SDK targeting pack.
2. Commercial Authenticode / EV code-signing certificates introduce recurring cost and identity/CA overhead that is not justified for an initial open-source `v1.0.0` release.
3. Users can verify every release artifact using published SHA-256 checksums (`SHA256SUMS.txt`), inspect the full source code, or build identical binaries locally from source.

### Consequences & Mitigations

- **SmartScreen / Defender prompts:** Windows SmartScreen and Microsoft Defender may warn on unsigned executables (`DeviceControl.App.Windows.exe`, `DeviceControl.Service.Windows.exe`) and extracted PowerShell scripts until reputation builds or unless built locally.
- **Mitigation:** Every release publishes `SHA256SUMS.txt` alongside `DeviceControl-v1.0.0-win-x64.zip` and the source archive, and documents reproducible local builds via `dotnet build -c Release` and [installer/build-release.ps1](../installer/build-release.ps1).
- **Revisit trigger:** Re-evaluate Authenticode signing after `v1.0.0` if adoption or enterprise deployment requirements justify certificate acquisition.

For the full security boundary and trust limits of Device Control, see [docs/trust-model.md](trust-model.md) and [docs/faq.md](faq.md).

---

## 2. User Verification Guide

Always verify downloaded release files **before** running the installer or bypassing a SmartScreen prompt.

### 2.1 Verify `SHA256SUMS.txt`

After downloading `DeviceControl-v1.0.0-win-x64.zip` and `SHA256SUMS.txt` into the same directory, run PowerShell to inspect the published checksums and verify the archive:

```powershell
# Print published checksums
Get-Content .\SHA256SUMS.txt

# Compute SHA-256 of the downloaded zip (lowercase to match SHA256SUMS.txt)
(Get-FileHash -Algorithm SHA256 .\DeviceControl-v1.0.0-win-x64.zip).Hash.ToLowerInvariant()
```

Confirm the computed hash matches the `DeviceControl-v1.0.0-win-x64.zip` line in `SHA256SUMS.txt`.

After extracting `DeviceControl-v1.0.0-win-x64.zip`, you can also verify the extracted binaries directly against `SHA256SUMS.txt`:

```powershell
Set-Location .\DeviceControl-v1.0.0-win-x64
(Get-FileHash -Algorithm SHA256 .\app\DeviceControl.App.Windows.exe).Hash.ToLowerInvariant()
(Get-FileHash -Algorithm SHA256 .\service\DeviceControl.Service.Windows.exe).Hash.ToLowerInvariant()
```

### 2.2 Verify the Source Archive

To verify the published source archive (`.zip` or `.tar.gz`):

```powershell
(Get-FileHash -Algorithm SHA256 .\DeviceControl-1.0.0-src.zip).Hash.ToLowerInvariant()
```

Compare the hash against the source archive entry in `SHA256SUMS.txt`, or clone the repository and verify the release tag `v1.0.0`:

```powershell
git clone https://github.com/Goldi-GitGud/Device-Control.git
cd Device-Control
git checkout v1.0.0
```

### 2.3 Build from Source (Requires .NET 10 SDK)

If you prefer not to run prebuilt unsigned binaries, build and package directly from source:

```powershell
# 1. Build the solution in Release mode (zero warnings)
dotnet build DeviceControl.sln -c Release

# 2. (Optional) Run automated unit and integration tests
dotnet test tests\Core.Tests\Core.Tests.csproj -c Release --no-build
dotnet test tests\Integration.Windows\Integration.Windows.csproj -c Release --no-build

# 3. Build the self-contained win-x64 release package and SHA256SUMS.txt
powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\build-release.ps1 -Version 1.0.0
```

[installer/build-release.ps1](../installer/build-release.ps1) stages the self-contained package under `dist\DeviceControl-v1.0.0-win-x64\`, creates `dist\DeviceControl-v1.0.0-win-x64.zip`, and writes `dist\SHA256SUMS.txt`.

### 2.4 SmartScreen, Defender, and UAC Prompts

Because `v1.0.0` binaries and scripts are unsigned:

1. **Mark-of-the-Web / SmartScreen prompt ("Windows protected your PC"):**
   - Windows may display *Microsoft Defender SmartScreen prevented an unrecognized app from starting* with **Publisher: Unknown publisher** when launching `DeviceControl.App.Windows.exe` or running extracted scripts.
   - **Before clicking "More info" -> "Run anyway":**
     1. Confirm `SHA256SUMS.txt` matches `DeviceControl-v1.0.0-win-x64.zip` and both `.exe` binaries (`app\DeviceControl.App.Windows.exe` and `service\DeviceControl.Service.Windows.exe`).
     2. Confirm you downloaded the archive from the official release page (or built it yourself with [installer/build-release.ps1](../installer/build-release.ps1)).
     3. Optionally unblock the verified `.zip` prior to extraction (`Unblock-File .\DeviceControl-v1.0.0-win-x64.zip`) so extracted files do not retain the internet Mark-of-the-Web zone tag.
2. **Microsoft Defender Antivirus:**
   - Global Raw Input hotkey observation and `LocalSystem` PnP device control can occasionally trigger heuristic warnings on unsigned binaries. If Defender flags a file, verify its SHA-256 hash against `SHA256SUMS.txt` or rebuild locally from source rather than disabling real-time protection globally.
3. **UAC Elevation Prompt:**
   - Running [installer/install.ps1](../installer/install.ps1) or [installer/uninstall.ps1](../installer/uninstall.ps1) (and using **Repair** / **Uninstall** inside **Settings -> Service & Setup**) requires Administrator elevation via UAC to register `DeviceControlService` and enforce `%ProgramFiles%\DeviceControl` / `%ProgramData%\DeviceControl` ACLs. The tray app (`DeviceControl.App.Windows.exe`) runs unelevated in your user session.

---

## 3. Release Checklist (`M5-6`)

> [!IMPORTANT]
> Do **not** tag or publish a release until both `M5-1` and `M5-2b` release test gates are completed and verified by the owner with no unresolved blocking defects.

1. **Verify Release Gates:**
   - [ ] All required `M5-1` Clean-Machine VM Matrix cases pass (Windows 11 25H2 clean VM, Windows 10 2004+ / 19041+ clean VM, Standard User & Administrator checks, upgrade & clean uninstall).
   - [ ] All `M5-2b` VM Crash & Power-Loss Matrix cases pass in a disposable VM (`AppKill`, `ServiceStop`, `ServiceKill`, `PostRebootVerify`).
2. **Verify Documentation & Changelog:**
   - [ ] Update [CHANGELOG.md](../CHANGELOG.md) (change `[1.0.0] - Unreleased` to the release date `YYYY-MM-DD`).
   - [ ] Confirm all markdown links across `README.md`, `CHANGELOG.md`, `docs/`, and `.github/ISSUE_TEMPLATE/bug_report.md` resolve cleanly.
3. **Build & Package Release Artifacts (`installer/build-release.ps1`):**
   - [ ] Run on a clean working tree:
     ```powershell
     powershell -NoProfile -ExecutionPolicy Bypass -File .\installer\build-release.ps1 -Version 1.0.0
     ```
   - [ ] Confirm `Core.Tests` and `Integration.Windows` pass with 0 warnings and 0 errors.
   - [ ] Confirm outputs exist in `dist\`:
     - `dist\DeviceControl-v1.0.0-win-x64.zip`
     - `dist\SHA256SUMS.txt`
4. **Create & Hash Source Archive:**
   - [ ] Create the source archive from the release commit/tag (e.g., `git archive --format=zip --prefix=DeviceControl-1.0.0/ -o dist\DeviceControl-1.0.0-src.zip HEAD`).
   - [ ] Compute its lowercase SHA-256 hash (`Get-FileHash -Algorithm SHA256 dist\DeviceControl-1.0.0-src.zip`) and append `<hash>  DeviceControl-1.0.0-src.zip` to `dist\SHA256SUMS.txt`.
   - [ ] Verify every entry in `dist\SHA256SUMS.txt` matches the produced artifacts.
5. **Tag Release:**
   - [ ] Create annotated tag `v1.0.0`:
     ```powershell
     git tag -a v1.0.0 -m "Device Control v1.0.0"
     git push origin v1.0.0
     ```
6. **Publish GitHub Release:**
   - [ ] Upload `DeviceControl-v1.0.0-win-x64.zip`, `SHA256SUMS.txt`, and the source archive (`DeviceControl-1.0.0-src.zip` / GitHub tag archive).
   - [ ] Paste the `[1.0.0]` release notes from [CHANGELOG.md](../CHANGELOG.md).
   - [ ] Highlight the unsigned release verification steps in [docs/release.md](release.md), trust boundaries in [docs/trust-model.md](trust-model.md), and troubleshooting in [docs/faq.md](faq.md).
