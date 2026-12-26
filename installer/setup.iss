; The installer, made with Inno Setup 6 (jrsoftware.org). Run scripts\package.ps1 to build it.
; Installs for this Windows user only, so it never asks for an administrator.
#define App "Taskbar Music"
#define Exe "TaskbarMusic.exe"
#ifndef Built
  #define Built "..\build"
#endif
#define Full GetVersionNumbersString(AddBackslash(Built) + Exe)
#define Version Copy(Full, 1, RPos(".", Full) - 1)
#define Page "https://github.com/gopikrishnaaditya/taskbar-music"

[Setup]
AppId={{6B7C1D0E-3C0B-4C58-9B63-5C0B7E0F4A21}
AppName={#App}
AppVersion={#Version}
AppVerName={#App} {#Version}
AppPublisher=Gopi
AppPublisherURL={#Page}
AppSupportURL={#Page}/issues
AppUpdatesURL={#Page}/releases
VersionInfoVersion={#Full}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
DefaultDirName={localappdata}\Programs\TaskbarMusic
DisableDirPage=yes
DirExistsWarning=no
DisableProgramGroupPage=yes
DisableReadyPage=yes
WizardStyle=modern dynamic
SetupIconFile=..\assets\app.ico
WizardSmallImageFile=icon.png
WizardSmallImageFileDynamicDark=icon.png
WizardImageFile=side.png
WizardImageFileDynamicDark=side.png
UninstallDisplayIcon={app}\{#Exe}
UninstallDisplayName={#App}
OutputBaseFilename=TaskbarMusic-Setup-{#Version}
Compression=lzma2/max
SolidCompression=yes
; The running widget is closed in the code below: it has no ordinary window to ask.
CloseApplications=no

[Messages]
WizardSelectTasks=Install {#App}
SelectTasksDesc=A YouTube Music widget for your taskbar
SelectTasksLabel2=It is installed for you only and needs no administrator. To remove it later, use Settings > Apps.
FinishedHeadingLabel=[name] is ready
FinishedLabel=Click the widget on your taskbar, or press Win + ` (the key left of 1), to open it.
FinishedLabelNoIcons=Click the widget on your taskbar, or press Win + ` (the key left of 1), to open it.

[Tasks]
; Only the first time. After that the widget's own menu decides, and an update leaves it alone.
Name: startup; Description: "Start {#App} with Windows"; Flags: unchecked; Check: FirstTime

[InstallDelete]
; The program under its old name. The app itself brings the settings along.
Type: filesandordirs; Name: "{localappdata}\Programs\NowPlayingWidget"

[Dirs]
; Removed again also when the folder was there before this installer.
Name: "{app}"; Flags: uninsalwaysuninstall

[Files]
Source: "{#Built}\{#Exe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\lib\*"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\{#App}"; Filename: "{app}\{#Exe}"; WorkingDir: "{app}"; Comment: "Show what's playing on the taskbar"

[Registry]
; The same entry the widget's "Start with Windows" writes.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "TaskbarMusic"; ValueData: """{app}\{#Exe}"""; Tasks: startup

[Run]
Filename: "{app}\{#Exe}"; Description: "Open {#App}"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

function FirstTime: Boolean;
begin
  Result := not DirExists(ExpandConstant('{localappdata}\TaskbarMusic')) and not DirExists(ExpandConstant('{localappdata}\NowPlayingWidget'));
end;

procedure CloseWidget;
var
  Code: Integer;
begin
  { Any copy, wherever it is: a new one steps aside while another runs. }
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#Exe} /IM NowPlayingWidget.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if Code = 0 then Sleep(1500);
end;

procedure CurPageChanged(Page: Integer);
begin
  if Page = wpSelectTasks then WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseWidget;
  Result := '';
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Data: String;
begin
  if Step = usUninstall then CloseWidget;
  if Step = usPostUninstall then
  begin
    RegDeleteValue(HKEY_CURRENT_USER, RunKey, 'TaskbarMusic');
    Data := ExpandConstant('{localappdata}\TaskbarMusic');
    if DirExists(Data) and not UninstallSilent then
      if MsgBox('Also delete your settings and YouTube Music sign-in from this PC?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(Data, True, True, True);
  end;
end;
