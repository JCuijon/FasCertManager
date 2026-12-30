; Inno Setup script for FAS Certificate Manager.
; Build with:  .\tools\Build.ps1 -Installer      (passes the version from the .csproj)
; or by hand:  iscc /DAppVersion=2026.1218.3 installer\FasCertManager.iss
;
; The Citrix DLLs belong to Citrix. dist\FasModule is NOT included unless you pass /DBundle=1 (private use only).

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#define AppName "FAS Certificate Manager"
#define AppExe "FasCertManager.exe"

[Setup]
AppId={{B7E1C1B2-6C0F-4B7A-9D55-3F1A2E8C9A41}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=FAS Certificate Manager
VersionInfoVersion={#AppVersion}.0
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\installer-out
OutputBaseFilename=FasCertManager-Setup-{#AppVersion}
SetupIconFile=..\src\FasCertManager.App\Assets\FasCertManager.ico
UninstallDisplayIcon={app}\{#AppExe}
LicenseFile=..\LICENSE
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; the app can be running in the system tray: ask Windows to close it during install/upgrade/uninstall
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
#ifdef Bundle
Source: "..\dist\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion createallsubdirs
#else
Source: "..\dist\*"; DestDir: "{app}"; Excludes: "FasModule,FasModule\*"; Flags: recursesubdirs ignoreversion createallsubdirs
#endif

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "Start {#AppName}"; Flags: nowait postinstall skipifsilent
