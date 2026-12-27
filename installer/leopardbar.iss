; Per-user installer, no administrator rights. Built by scripts\build.ps1, which publishes both programs first.
#define Bin "..\artifacts\publish"
#define Version Copy(GetVersionNumbersString(Bin + "\LeopardBar.exe"), 1, RPos(".", GetVersionNumbersString(Bin + "\LeopardBar.exe")) - 1)
#define Repo "https://github.com/finnwasabi/leopard-bar"
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"

[Setup]
AppId={{B0A4C2E1-6C0B-4B7E-9A55-3F1D7C92E916}
AppName=Leopard Bar
AppVersion={#Version}
AppVerName=Leopard Bar {#Version}
AppPublisher=finnwasabi
AppPublisherURL={#Repo}
AppSupportURL={#Repo}/issues
AppUpdatesURL={#Repo}/releases
VersionInfoVersion={#Version}
; An older installation stays where it is.
DefaultDirName={localappdata}\Programs\LeopardBar
PrivilegesRequired=lowest
MinVersion=10.0.19041
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
DisableDirPage=yes
; The licence asks nothing of someone who only uses the program, so there is no page to accept it.
WizardStyle=modern dynamic
WizardSmallImageFile=wizard-small-100.bmp,wizard-small-150.bmp,wizard-small-200.bmp,wizard-small-250.bmp
SetupIconFile=..\assets\icon\leopardbar.ico
UninstallDisplayIcon={app}\LeopardBar.exe
UninstallDisplayName=Leopard Bar
OutputDir=..\artifacts\installer
OutputBaseFilename=LeopardBar-Setup-{#Version}
Compression=lzma2/max
SolidCompression=yes
; Both programs are asked to quit in PrepareToInstall instead, so that the panel is cleared.
CloseApplications=no

[Tasks]
Name: "autostart"; Description: "Start with Windows, so the display is on when you sign in"

[InstallDelete]
; What versions before 1.0 left here, and themes and fonts that a newer version may have dropped.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\LeopardBar.deps.json"
Type: files; Name: "{app}\LeopardBar.runtimeconfig.json"
Type: filesandordirs; Name: "{app}\themes"
Type: filesandordirs; Name: "{app}\fonts"

[Files]
; For PrepareToInstall: the new agent also knows how to quit an old one.
Source: "{#Bin}\LeopardBar.Agent.exe"; Flags: dontcopy
Source: "{#Bin}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\native\turbojpeg\LICENSE.md"; DestDir: "{app}\licenses"; DestName: "libjpeg-turbo.md"; Flags: ignoreversion
Source: "..\native\turbojpeg\README.ijg"; DestDir: "{app}\licenses"; DestName: "ijg.txt"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Leopard Bar"; Filename: "{app}\LeopardBar.exe"; Comment: "Panel, themes and settings"

[Registry]
; Only a first installation sets it. After that it is the switch in Settings that counts.
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "LeopardBar"; ValueData: """{app}\LeopardBar.Agent.exe"""; Tasks: autostart; Check: FirstInstall
Root: HKCU; Subkey: "{#RunKey}"; ValueType: none; ValueName: "LeopardBar"; Flags: dontcreatekey uninsdeletevalue

[Run]
; Started by the shell, so that the programs do not inherit anything from the one that ran the installer.
Filename: "{win}\explorer.exe"; Parameters: """{app}\LeopardBar.Agent.exe"""; Flags: nowait; Check: StartAgent
Filename: "{app}\LeopardBar.exe"; Description: "Open Leopard Bar"; Flags: nowait postinstall skipifsilent
Filename: "{win}\explorer.exe"; Parameters: """{app}\LeopardBar.exe"""; Flags: nowait; Check: ReopenApp

[Code]
var
  First, HadAgent, HadApp: Boolean;

function InitializeSetup: Boolean;
begin
  HadAgent := CheckForMutexes('Local\LeopardBar.Agent');
  HadApp := CheckForMutexes('Local\LeopardBar.App');
  Result := True;
end;

function FirstInstall: Boolean;
begin
  Result := First;
end;

{ A silent update brings back only what was running. }
function StartAgent: Boolean;
begin
  Result := HadAgent or not WizardSilent;
end;

function ReopenApp: Boolean;
begin
  Result := WizardSilent and HadApp;
end;

procedure InitializeWizard;
begin
  First := not FileExists(ExpandConstant('{localappdata}\Programs\LeopardBar\LeopardBar.Agent.exe'));
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectTasks) and not First;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  First := not FileExists(ExpandConstant('{app}\LeopardBar.Agent.exe'));
  ExtractTemporaryFile('LeopardBar.Agent.exe');
  if not Exec(ExpandConstant('{tmp}\LeopardBar.Agent.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    if Code = 2 then
      Result := 'Leopard Bar is open with unsaved changes. Save or discard them, then try again.'
    else
      Result := 'Leopard Bar is still running. Quit it from its icon next to the clock, then try again.';
end;

function InitializeUninstall: Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{app}\LeopardBar.Agent.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  if not Result and not UninstallSilent then
    MsgBox('Leopard Bar is still open. Close it, then uninstall again.', mbError, MB_OK);
end;
