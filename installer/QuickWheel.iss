; QuickWheel per-user installer (Inno Setup 6.3+).
; Defaults to a current-user install under LocalAppData: no UAC prompt, no desktop icon,
; no taskbar pin. The only shortcut is the Start Menu entry chosen by the user.

#ifndef AppVersion
  #define AppVersion "1.6.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

[Setup]
AppId={{6F20B8B8-0C6C-4A3D-9D61-6D2D0A8F5C11}
AppName=QuickWheel
AppVersion={#AppVersion}
AppVerName=QuickWheel {#AppVersion}
AppPublisher=QuickWheel contributors
VersionInfoVersion={#AppVersion}.0
VersionInfoProductVersion={#AppVersion}
VersionInfoCompany=QuickWheel contributors
VersionInfoProductName=QuickWheel
VersionInfoDescription=QuickWheel per-user installer (unsigned)
DefaultDirName={localappdata}\Programs\QuickWheel
DefaultGroupName=QuickWheel
DisableProgramGroupPage=yes
DisableWelcomePage=yes
DisableReadyPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=QuickWheel-Setup-v{#AppVersion}
SetupIconFile=..\src\QuickWheel\Assets\QuickWheel.ico
UninstallDisplayIcon={app}\QuickWheel.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
LicenseFile=..\LICENSE

[Languages]
Name: "chinesesimplified"; MessagesFile: "Languages\ChineseSimplified.isl"

[Tasks]
; No desktop icon task and no taskbar pin task on purpose: QuickWheel lives in the tray.

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "uninstall-cleanup.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
; Only a Start Menu shortcut. No {autodesktop} and no taskbar pinning.
Name: "{autoprograms}\QuickWheel"; Filename: "{app}\QuickWheel.exe"; WorkingDir: "{app}"; IconFilename: "{app}\QuickWheel.exe"; Comment: "QuickWheel 托盘快捷键轮盘"

[Run]
Filename: "{app}\QuickWheel.exe"; Description: "启动 QuickWheel（托盘运行）"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\uninstall-cleanup.ps1"" -InstallDir ""{app}"""; Flags: runhidden waituntilterminated; RunOnceId: "QuickWheelUninstallCleanup"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\app"
Type: dirifempty; Name: "{app}"
