; Inno Setup script for SARAFF DjVuFolio (Windows x64).
; Build with Inno Setup 6:
;   iscc installer\SARAFF.DjVuFolio.iss
; Code signing is intentionally omitted (budget constraints).

#define AppName "SARAFF DjVuFolio"
#ifndef AppVersion
  #define AppVersion "1.8.0"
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

[CustomMessages]
russian.TasksIntegration=Интеграция с системой
english.TasksIntegration=System integration
russian.TaskContextMenu=Контекстное меню Проводника для файлов и папок
english.TaskContextMenu=Explorer context menu for files and folders
russian.TaskAssociateDjvu=Связать файлы .djvu/.djv с SARAFF DjVuFolio
english.TaskAssociateDjvu=Associate .djvu/.djv files with SARAFF DjVu Folio

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "contextmenu"; Description: "{cm:TaskContextMenu}"; GroupDescription: "{cm:TasksIntegration}"
Name: "assoc"; Description: "{cm:TaskAssociateDjvu}"; GroupDescription: "{cm:TasksIntegration}"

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

[Code]
procedure RunIntegration(const Parameters: String);
var
  ResultCode: Integer;
  CliPath: String;
begin
  CliPath := ExpandConstant('{app}\dvfolio\dvfolio.exe');
  if FileExists(CliPath) then
    Exec(CliPath, Parameters, ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Parameters: String;
begin
  if CurStep = ssPostInstall then
  begin
    Parameters := 'integrate install --app ' + AddQuotes(ExpandConstant('{app}\DjVuFolio\DjVuFolio.exe'));
    if WizardIsTaskSelected('contextmenu') then
      Parameters := Parameters + ' --context-menu'
    else
      Parameters := Parameters + ' --no-context-menu';
    if WizardIsTaskSelected('assoc') then
      Parameters := Parameters + ' --assoc'
    else
      Parameters := Parameters + ' --no-assoc';
    RunIntegration(Parameters);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RunIntegration('integrate uninstall');
end;
