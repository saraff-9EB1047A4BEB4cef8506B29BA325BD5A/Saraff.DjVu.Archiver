; Inno Setup script for SARAFF DjVuFolio (Windows x64).
; Build with Inno Setup 6:
;   iscc installer\SARAFF.DjVuFolio.iss
; Code signing is intentionally omitted (budget constraints).

#define AppName "SARAFF DjVuFolio"
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define SourceRoot "..\artifacts\win-x64"

[Setup]
AppId={{8E7B6C5A-3F4D-4B2A-9C1D-7A6E5F4B3C2D}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=SARAFF
DefaultDirName={autopf}\SARAFF DjVuFolio
DefaultGroupName=SARAFF DjVuFolio
DisableProgramGroupPage=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=SARAFF.DjVuFolio-Setup-x64
Compression=lzma2
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible
ArchitecturesAllowed=x64compatible
PrivilegesRequired=lowest
WizardStyle=modern
SetupIconFile=..\src\Saraff.DjVu.Archiver.App\Assets\DjVuFolio.ico
UninstallDisplayIcon={app}\DjVuFolio\DjVuFolio.exe

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceRoot}\DjVuFolio\*"; DestDir: "{app}\DjVuFolio"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#SourceRoot}\dvfolio\*"; DestDir: "{app}\dvfolio"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\SARAFF.DjVuFolio-user-guide.md"; DestDir: "{app}"; DestName: "USER-GUIDE.md"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\SARAFF DjVuFolio"; Filename: "{app}\DjVuFolio\DjVuFolio.exe"
Name: "{autodesktop}\SARAFF DjVuFolio"; Filename: "{app}\DjVuFolio\DjVuFolio.exe"; Tasks: desktopicon
Name: "{autoprograms}\SARAFF DjVuFolio CLI"; Filename: "{cmd}"; Parameters: "/k ""{app}\dvfolio\dvfolio.exe"""

[Run]
Filename: "{app}\DjVuFolio\DjVuFolio.exe"; Description: "{cm:LaunchProgram,SARAFF DjVuFolio}"; Flags: nowait postinstall skipifsilent
