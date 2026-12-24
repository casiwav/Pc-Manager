; Fosheptic Windows Installer Script (Inno Setup 6)
; Installs runtime files into C:\Program Files\Fosheptic\ and creates a clean Desktop shortcut.

#ifndef MyAppVersion
  #define MyAppVersion "1.2.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\release"
#endif

#define MyAppName "Fosheptic PC Manager"
#define MyAppPublisher "Fosheptic Contributors"
#define MyAppExeName "FOSHEPTIC.exe"

[Setup]
AppId={{8F4E2D1A-6C9B-4A7E-9D3C-5B1F8E2A7C40}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\Fosheptic
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
InfoBeforeFile=SETUP_README.md
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=Fosheptic-Setup-{#MyAppVersion}
SetupIconFile=..\scanner\assets\brand-f.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "Start Fosheptic automatically with Windows (System Tray)"; GroupDescription: "Startup:"; Check: IsNewInstallDir

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "SETUP_README.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; The app registers the task itself (runs on battery, no time limit). Only on a fresh install,
; so an update never turns autostart back on after the user turned it off.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--register-autostart"; Tasks: autostart; Check: IsFreshInstall; Flags: runhidden waituntilterminated
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent shellexec
Filename: "{app}\{#MyAppExeName}"; Flags: nowait skipifnotsilent shellexec

[UninstallRun]
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""FoshepticAutoStart"" /F"; Flags: runhidden waituntilterminated

[Code]
const
  AppInstanceMutex = 'Local\Fosheptic_SingleInstance_v1';

var
  FreshInstall: Boolean;

{ Asks a running Fosheptic to close completely, so its files are not locked and it can
  put the GPU fan and power plan back. Versions up to 1.2.0 ignore --exit; for those
  CloseApplications handles the files. }
procedure CloseRunningApp();
var
  ExePath: String;
  ResultCode, Attempt: Integer;
begin
  if not CheckForMutexes(AppInstanceMutex) then
    exit;
  ExePath := ExpandConstant('{app}\{#MyAppExeName}');
  if FileExists(ExePath) then
    Exec(ExePath, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  { The in-app updater closes the app by itself; give it a moment too. }
  for Attempt := 1 to 40 do
  begin
    if not CheckForMutexes(AppInstanceMutex) then
      break;
    Sleep(250);
  end;
  Sleep(500);
end;

{ Hides the autostart choice on an update: the app keeps the existing choice. }
function IsNewInstallDir(): Boolean;
begin
  Result := not FileExists(AddBackslash(WizardDirValue) + '{#MyAppExeName}');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  { Evaluated before any file is copied. }
  FreshInstall := not FileExists(ExpandConstant('{app}\{#MyAppExeName}'));
  CloseRunningApp();
  Result := '';
end;

function IsFreshInstall(): Boolean;
begin
  Result := FreshInstall;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    CloseRunningApp();
end;
