# Changelog

## v1.6.2 — 2026-12-23

### Fixed — UI thread / input-hook stalls after switching

- **The v1.6.1 foreground fix no longer blocks the WPF UI thread.** `WindowActivator` previously enumerated every top-level window, read process/version metadata and then waited with synchronous `Thread.Sleep` polls (up to ~1 s in the worst path) on the UI thread. That thread also services the global low-level keyboard/mouse hooks installed by QuickWheel, so every switch could briefly starve system input — especially noticeable while a heavy game was running.
  - Window enumeration / scoring now runs on a `Task.Run` worker; foreground restore and verification use `Task.Delay`-based async polling instead of `Thread.Sleep`, leaving the message pump and hooks responsive.
  - The "already matched a window → never fall back to launching a second copy" rule from v1.6.1 is unchanged, as are the restore/focus fallbacks (including minimized WeChat/Qt windows).
- **Backdrop capture and blur no longer run synchronously on the UI thread while opening the wheel.** `BackdropBlur.TryCapture` (GDI screen copy + three-pass CPU blur) now runs on a background task before the overlay is shown. If the trigger is released while capture is in flight, the show is aborted safely.
- **Full-screen games/videos skip the expensive path.** When the foreground window covers the whole monitor (or the shell reports D3D exclusive full-screen), v1.6.2 skips the desktop capture/blur and the 135 ms open animation, using the existing soft pastel glass fallback instead. Normal windows keep the real frosted backdrop.
- Added diagnostic timing logs: `enumMs` on window matches, `focusWaitMs` / `uiAsync=true` on activations, and `captureMs` / `BACKDROP_SKIPPED` on wheel backdrop preparation.

### Added

- End-to-end self-test check `existing_window_test_ui_thread_responsive_during_activation`: a 10 ms `DispatcherTimer` heartbeat runs from trigger release through activation and fails if the UI thread stalls ≥200 ms. v1.6.2 measured max gaps of 23–32 ms.
- Core test for the full-monitor heuristic (`fullscreen_heuristic_distinguishes_full_monitor_from_work_area`).
- Hidden diagnostic CLI `--foreground-state` (logs `EVENT FOREGROUND_STATE fullscreen=True/False`; exit 0 = fullscreen detected, 1 = not).
- `cursor_follow_release_confirms_highlighted_target` now selects the running self-test target instead of assuming a user app at angle 0 is open; it no longer fails just because WeChat is pinned but closed.

### Measured before / after

- v1.6.1 real log baseline (`%APPDATA%\QuickWheel\logs\quickwheel.log`, 2026-12-23): 10 matched activations, match → "window activation" median 208 ms / max 360 ms (includes the intentional 80 ms verify delay), so synchronous UI blocking reached ≈280 ms (median ≈128 ms). 26 wheel shows: hold → wheel window shown median 86 ms / max 1383 ms; capture+blur on the UI thread median 36 ms / max 463 ms; taskbar read runs on a worker (median 42 ms / max 1030 ms). The 16:39:05 Minecraft session showed 720 ms hold → shown: 344 ms hold→taskbar done (worker; read itself logged 312 ms) + 246 ms capture/blur (UI thread) + 130 ms window show.
- v1.6.2 debug self-test (same activation path): UI thread heartbeat max gap **23–32 ms**; window enumeration **1–20 ms** on worker; foreground wait **29–31 ms** asynchronous; capture **24–83 ms** on worker; full-screen detector verified with a synthetic full-monitor window (`fullscreen=True`, exit 0). Final release-build measurements and selftest counts are recorded below after verification.

### Verification

- v1.6.2 verification build: core tests **35/35**; CapsLock end-to-end **102/102**; F9 end-to-end **100/100**. The new UI heartbeat measured max gaps of **22.2 ms** (CapsLock) and **19.2 ms** (F9) during the release→activation transition, with `focusWaitMs=29` for the minimized-target switch and `enumMs=0–21`; backdrop capture was `captureMs=30–50 async=true`.
- The full-screen detector was verified against a synthetic borderless window covering the primary monitor (`--foreground-state` → `fullscreen=True`, exit 0).
- v1.6.2 remains **unsigned**; checksums and SmartScreen instructions unchanged.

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
