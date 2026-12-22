# Changelog

## v1.6.0 — 2026-12-22

### Added

- Per-user **Inno Setup installer** (`QuickWheel-Setup-v1.6.0.exe`): installs to `%LOCALAPPDATA%\Programs\QuickWheel` with no administrator requirement, creates a Start Menu shortcut only (no desktop icon, no taskbar pin), and includes a complete uninstaller.
- Three-way startup setting: **Off / Normal (recommended) / Administrator**. Fresh installs default to normal per-user startup via `HKCU\...\Run\QuickWheel` with no elevation. Existing v1.5 configs with `AutoStart=true` are silently preserved as Administrator mode; `AutoStart=false` maps to Off.
- Safe automatic cleanup of old ASCII relocation copies under `...\QuickWheel\app` (keeps the running copy and the newest other version).
- Log rotation at ~768 KB, retaining one `quickwheel.log.old`.
- `SHA256SUMS.txt` release asset, public README, LICENSE (MIT), SECURITY.md, this changelog, and a GitHub Actions workflow that builds/tests/uploads artifacts and attaches them to tag releases.
- Uninstall cleanup for the normal Run entry, the `QuickWheel Autostart` task (when present), and relocation copies in LocalAppData/ProgramData/Public; config/logs under `%APPDATA%\QuickWheel` are preserved by default.

### Changed

- Settings shows the new three-option startup selector; the helper text explains that normal requires no elevation and switching modes may request UAC.
- Installer/portable assets now use ASCII file names: `QuickWheel-Setup-v1.6.0.exe` and `QuickWheel-v1.6.0-win-x64.zip`.
- Fresh v1.6 config schema is version 2 (`StartupMode` field); legacy schema 1 files are resolved without a warning and remain compatible.

### Verification

- Core tests expanded to 34 cases (startup mode migration, log rotation threshold, relocation-cleanup policy).
- Final release validation: core 34/34; CapsLock end-to-end 93/93; F9 end-to-end 91/91 (check counts vary with the number of taskbar apps present).
- Verified with a limited-privilege scheduled task: per-user install succeeded with `adminRole=False`; fresh run registered normal auto-start with `elevated=False`, `startupMode=Normal`; admin task absent.
- Uninstall verified to remove installation files, Start Menu shortcut, Run entry, admin task and relocation copies while preserving `%APPDATA%\QuickWheel` config.
- v1.6.0 is **unsigned**; releases include checksums and clear SmartScreen instructions.

## v1.5.0 — 2026-12-21

- iOS-style white frosted-glass wheel with real desktop capture blurred behind the wheel; final transparency tuned so the desktop visibly shows through (white mix 10%, lighter milk layer).
- Icon-only wheel ring; current app name and mouse-icon hints “切换 / 关闭” in the center; page pill; selected icon reveals app name in the hub.
- One-shot 0.34 s selection motion: spring scale, slight lift, blue glow and ripple; respects `ClientAreaAnimation`.
- Settings window and shortcut editor restyled with light iOS theme and light DWM title bars.
- 32 core tests; CapsLock 88/88 and F9 86/86 end-to-end self-tests.

## v1.4.0 — 2026-12-21

- Optional administrator restart from tray; default-on administrator logon task (now superseded for fresh v1.6 installs by the normal default).
- Swallow the matching right-button-up after cancel to prevent a leaked desktop context menu.
- Administrator auto-start settings checkbox and helper apply flow.

## v1.3.0 and earlier

- Clamped virtual-joystick selection model, center dead-zone, two wheel pages (taskbar apps + editable system shortcuts), hover-follow compatibility mode, tray UI and UIA relocation for non-ASCII paths.
