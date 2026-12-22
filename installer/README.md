# QuickWheel installer

The release installer is built with **Inno Setup 6.7.4** from `QuickWheel.iss`.

## Build

From the repository root after installing Inno Setup 6:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\publish.ps1 `
  -DotnetPath "C:\Program Files\dotnet\dotnet.exe" `
  -InnoSetupPath "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
```

`publish.ps1` reads the version from `VERSION`, publishes the self-contained app, creates the portable zip, compiles the installer and writes `dist/SHA256SUMS.txt`.

To rebuild only the installer from an existing `artifacts/publish` directory:

```powershell
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" `
  /DAppVersion=1.6.1 `
  /DSourceDir="$PWD\artifacts\publish" `
  /DOutputDir="$PWD\dist" `
  installer\QuickWheel.iss
```

## Design choices

- `PrivilegesRequired=lowest`, default directory `{localappdata}\Programs\QuickWheel`: per-user install with no UAC and HKCU uninstall registration.
- `[Icons]` contains **only** `{autoprograms}\QuickWheel`. There is no `{autodesktop}` icon and no taskbar pinning task.
- `[Files]` copies the self-contained `artifacts/publish` directory plus `uninstall-cleanup.ps1`.
- `[Run]` offers a post-install “启动 QuickWheel（托盘运行）” checkbox; silent installs skip it.
- `[UninstallRun]` invokes `uninstall-cleanup.ps1` before files are removed. The script:
  - asks the installed exe to `--exit` so an existing instance stops cleanly;
  - removes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\QuickWheel`;
  - removes the `QuickWheel Autostart` scheduled task if present;
  - removes QuickWheel relocation folders under LocalAppData/ProgramData/Public;
  - self-elevates via `runas` only if one of those protected items still needs administrator rights;
  - preserves `%APPDATA%\QuickWheel` config and logs by default.
- No signing step is configured yet. Release assets are unsigned and documented as such; a SignPath Foundation application is a planned follow-up after the repository is public and eligible.

## Manual install/uninstall smoke test

Run the installer from a path outside any low-integrity workspace copy (e.g. release download or `%TEMP%`) so Windows does not inherit a Low integrity label:

```powershell
& .\QuickWheel-Setup-v1.6.1.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
# later
& "$env:LOCALAPPDATA\Programs\QuickWheel\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART
```

After install check that only the Start Menu shortcut exists, `HKCU\...\Uninstall\{AppId}_is1` points at the per-user folder, and no `HKCU\...\Run\QuickWheel` value exists until the app is first launched. After uninstall confirm the task, Run value, relocation copies, installed files and Start Menu shortcut are gone while `%APPDATA%\QuickWheel\config.json` is preserved.
