; Chrome Profile Backup & Restore Manager - Inno Setup installer script
; Build (see .github/workflows/build.yml):
;   ISCC.exe /DSourceDir=<publish folder> /DOutputDir=<output folder> installer\ChromeProfileBackup.iss
; Produces: ChromeProfileBackup-Setup-v0.1.2.exe

#ifndef SourceDir
  #define SourceDir "..\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "Chrome Profile Backup & Restore Manager"
#define AppVersion "0.1.2"
#define AppPublisher "Isaac PC"
#define AppExeName "ChromeProfileBackup.exe"

[Setup]
AppId={{8F3B2A41-6C7D-4E2A-9B51-7D4C1E0A5F90}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} v{#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={localappdata}\Programs\ChromeProfileBackupManager
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir={#OutputDir}
OutputBaseFilename=ChromeProfileBackup-Setup-v{#AppVersion}
SetupIconFile=..\assets\app.ico
UninstallDisplayIcon={app}\app.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
; Windows 10 / 11, 64-bit only
MinVersion=10.0.10240
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Per-user install: no administrator needed (Chrome profile data is per-user).
; HKLM registry restore, if the user ever ticks it, needs "Run as administrator".
PrivilegesRequired=lowest
ChangesAssociations=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "cpbassoc"; Description: "Open .cpb backup packages with this app"; GroupDescription: "File association:"

[Files]
Source: "{#SourceDir}\{#AppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\assets\app.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\USER-MANUAL.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\docs\PACKAGE-FORMAT.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\app.ico"
Name: "{group}\Uninstall {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; IconFilename: "{app}\app.ico"; Tasks: desktopicon

[Registry]
; Optional .cpb file association (per-user, only when the task is ticked)
Root: HKCU; Subkey: "Software\Classes\.cpb"; ValueType: string; ValueName: ""; ValueData: "ChromeProfileBackup.Package"; Flags: uninsdeletevalue; Tasks: cpbassoc
Root: HKCU; Subkey: "Software\Classes\ChromeProfileBackup.Package"; ValueType: string; ValueName: ""; ValueData: "Chrome profile backup package"; Flags: uninsdeletekey; Tasks: cpbassoc
Root: HKCU; Subkey: "Software\Classes\ChromeProfileBackup.Package\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\app.ico"; Tasks: cpbassoc
Root: HKCU; Subkey: "Software\Classes\ChromeProfileBackup.Package\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#AppExeName}"" ""%1"""; Tasks: cpbassoc

[Run]
Filename: "{app}\{#AppExeName}"; Description: "Launch {#AppName} v{#AppVersion}"; Flags: nowait postinstall skipifsilent
