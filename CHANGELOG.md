# Changelog

## v1.6.1 — 2026-12-23

### Fixed

- **Selecting an already-running app no longer launches a second instance.** Both wheels now look for an existing top-level window first (taskbar apps and user-configured shortcuts alike). When a matching window is found, the app restores it if minimized and brings it to the foreground; it launches only when no window exists.
- Windows whose minimized restore is asynchronous (observed with the Qt-based Weixin/微信 main window) are now handled correctly: the old code called `ShowWindow(SW_RESTORE)` and checked the foreground state in the same instant, saw the previous foreground window, then fell through to launching another instance. The new activation waits for the restore, attaches to foreground/target input queues if needed, and verifies the result.
- If a matching existing window was found but Windows refuses to let it become foreground, the activation now returns a clear failure instead of falling back to launching a duplicate.
- V1.6.1 also makes the existing-window path work for user-defined shortcuts (second wheel), resolving `.exe`, `.lnk`, and `shell:AppsFolder\...` targets and matching by executable path/file name, AUMID, window title, and process metadata.

### Added

- Regression coverage inside the end-to-end self-test: a minimized test target is restored and focused through the real wheel without relaunching its process; the shortcut launcher is separately verified against the same running window.
- Diagnostic CLI `--activate-existing <display-name>`: tries only to restore/focus an already-running taskbar app and never launches a new instance (exit 0 switched, 2 app not found, 3 no existing window, 4 focus failed).

### Verification

- Debug-build Weixin/微信 check: matched `微信` (pid 32640, Qt window, `iconic=True`), restored and foregrounded the same HWND; Weixin process count stayed 5 -> 5 and main-window count stayed 1 -> 1.
- Final v1.6.1 release build: core tests 34/34; CapsLock end-to-end 101/101; F9 end-to-end 99/99 (includes 8 new existing-window/minimized-target/shortcut regression checks).
- Real Weixin/微信 final-release check: miniaturized WeChat (`iconic=True`) became foreground on the same HWND; total Weixin processes 5 -> 5, main-window processes 1 -> 1; no second instance.
- v1.6.1 remains **unsigned**; checksums and SmartScreen instructions unchanged.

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
