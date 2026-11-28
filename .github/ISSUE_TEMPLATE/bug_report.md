---
name: Bug report
about: Report a bug in Device Control with environment details and an inspected local diagnostic bundle
title: "[Bug]: "
labels: bug
assignees: ''
---

## Summary

<!-- Describe what happened and what you expected to happen instead. -->

## Environment

- **Device Control version / commit:** <!-- e.g. v1.0.0 or git commit SHA -->
- **Windows edition & build (`winver`):** <!-- e.g. Windows 11 Pro 25H2 (build 26200) or Windows 10 2004+ (build 19041+) -->
- **Account type:** <!-- Standard User / Administrator -->
- **Install method:** <!-- Release package (installer/install.ps1) / Built from source -->
- **Affected area:** <!-- Mic / Camera / Bluetooth / WiFi / Ethernet / Panic All / Hotkeys / Settings UI / Service & Recovery / Installer -->

## Steps to Reproduce

1. 
2. 
3. 

## Diagnostic Bundle (Local Export)

Device Control provides a **100% local** diagnostic exporter (no telemetry or network upload):

1. Open the tray menu -> **Settings...** -> **Logs**.
2. Click **Export Bundle...** and save the `.zip` archive locally.
3. The archive contains:
   - `manifest.json` (export timestamp, counts, warnings)
   - `app-logs/` (raw tray application JSONL logs)
   - `service-logs/` (raw `DeviceControlService` JSONL logs)
   - `config-sanitized.json` (configuration snapshot with Launch action `arguments` replaced by `<redacted>` and `%USERPROFILE%` paths masked)

> [!WARNING]
> **Inspect raw logs before posting publicly!**
> While `config-sanitized.json` redacts launch arguments and masks `%USERPROFILE%`, the files inside `app-logs/` and `service-logs/` are **raw log files** and may contain device instance IDs, adapter names, configured executable/script filenames, or local diagnostic details. Review every file you attach or paste and remove anything you do not want public.

- [ ] I exported a diagnostic bundle via **Settings -> Logs -> Export Bundle...**
- [ ] I inspected `app-logs/`, `service-logs/`, and `config-sanitized.json` and scrubbed any sensitive information before posting

## Logs / Additional Context

<!-- Attach your inspected diagnostic bundle or paste the relevant scrubbed log lines and screenshots here. -->
