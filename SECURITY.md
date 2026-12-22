# Security Policy / 安全说明

## Supported versions

Security fixes are provided for the latest release line (currently **v1.6.x**). Older versions may still be present on disk and should be removed when upgrading.

## Reporting a vulnerability

Please report security issues **privately** using this repository's GitHub **Security → Report a vulnerability** (GitHub Security Advisories) instead of opening a public issue with exploit details. If private reporting is not enabled yet, open a minimal issue asking the maintainer to enable a private channel, without including vulnerability details.

Useful details: affected version (`QuickWheel.exe` file version), Windows build, reproduction steps, and the relevant lines from `%APPDATA%\QuickWheel\logs\quickwheel.log` (remove personal information first). This is a small volunteer project; no response-time guarantee is offered, but legitimate reports will be reviewed as time permits.

## Release integrity and code signing

- Releases are currently **unsigned**. Download only from this repository's **Releases** page, verify the asset with the attached `SHA256SUMS.txt`, and treat SmartScreen/UAC "unknown publisher" prompts accordingly.
- The project does not distribute a self-signed root certificate or ask users to install one.
- Planned path: once the repository is public and meets the eligibility requirements, apply for free code signing for open-source projects through [SignPath Foundation](https://signpath.org/). Until a trusted signature is actually present, release notes and README will continue to state that builds are unsigned.
- The installer and the main executable are the intended signing targets. Source archives and checksum files are not signed.

## Scope and security model

- QuickWheel uses global low-level keyboard/mouse hooks while running. The wheel runs locally and does not send input to other applications while it is open; left-click is consumed to cycle wheels and the matching right-button-up is consumed to prevent a context menu.
- To show frosted glass, QuickWheel briefly captures the pixels behind the wheel and blurs them in memory. The snapshot is not written to disk or transmitted, and is discarded when the wheel hides. If capture fails it falls back to a synthetic gradient.
- Optional startup modes:
  - **Normal** writes only `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\QuickWheel` for the current user.
  - **Admin** creates only the current user's Task Scheduler task `QuickWheel Autostart` (ONLOGON, highest available) through `schtasks.exe`. Changing it from a non-elevated process starts the same executable with `--autostart-apply` via Windows `runas` and waits for the helper.
  - **None** removes both QuickWheel-owned startup entries.
- The app is intentionally offline: no update checker, telemetry, analytics, network calls, or remote code loading. Shortcut targets/arguments are user-configured in the local config and are launched only when selected.
- Uninstall removes QuickWheel-owned files, shortcuts, startup entries and relocation copies, while keeping `%APPDATA%\QuickWheel` user configuration/logs by default. See `docs/使用说明.txt`.
- The app runs with the privileges of the account that launches it. Admin mode is opt-in; when running elevated, applications launched through the wheel may inherit elevation. Prefer normal mode unless you need to interact with elevated foreground windows.

## Known limitations relevant to security review

- No real code-signing certificate is configured yet; see above.
- Screen capture can be blocked by some secure/DRM/protected desktop scenarios; the app then falls back to gradient glass. This has not been exhaustively tested across protected environments.
- UAC cancellation and standard-UAC prompt behavior have not been verified on a machine with interactive UAC prompts. The development machine elevates administrators without a prompt.
- This project has not undergone an independent third-party security audit.
