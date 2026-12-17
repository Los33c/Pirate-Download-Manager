; Built by build.ps1, which passes Version and SourceDir.
#define AppName "Pirate Download Manager"
#define HostKey "NativeMessagingHosts\com.piratedm.host"

[Setup]
AppId={{6D2B8A3E-6E0B-4B43-9C5E-0F6B7C2A9D51}
AppName={#AppName}
AppVersion={#Version}
AppVerName={#AppName} {#Version}
AppPublisher={#AppName}
VersionInfoVersion={#Version}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
UninstallDisplayIcon={app}\PirateDM.exe
UninstallDisplayName={#AppName}
OutputDir=..\dist
OutputBaseFilename=PirateDownloadManager-{#Version}-Setup
SetupIconFile=..\src\PDM.App\app.ico
WizardStyle=modern
ShowLanguageDialog=auto
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline dialog
CloseApplications=no

#include "languages.iss"

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; Files from an older version must not mix with the new runtime.
Type: filesandordirs; Name: "{app}\extension"
Type: filesandordirs; Name: "{app}\hosts"
Type: files; Name: "{app}\*.dll"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\PirateDM.exe"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\PirateDM.exe"; Tasks: desktopicon

[Registry]
; Lets the browser extension find the connector.
Root: HKA; Subkey: "Software\Google\Chrome\{#HostKey}"; ValueType: string; ValueData: "{app}\com.piratedm.host.json"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Microsoft\Edge\{#HostKey}"; ValueType: string; ValueData: "{app}\com.piratedm.host.json"; Flags: uninsdeletekey

[Run]
Filename: "{app}\PirateDM.exe"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\PirateDM.exe"; Parameters: "--exit"; RunOnceId: "ExitApp"; Flags: runhidden

[Code]
{ An update replaces files in use, so ask the running app to save its downloads and leave first. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\PirateDM.exe')) then
    ExecAsOriginalUser(ExpandConstant('{app}\PirateDM.exe'), '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step <> usPostUninstall then
    exit;
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'PirateDownloadManager');
  if UninstallSilent then
    exit;
  if MsgBox(CustomMessage('DeleteData'),
            mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
  begin
    DelTree(ExpandConstant('{userappdata}\PirateDownloadManager'), True, True, True);
    DelTree(ExpandConstant('{localappdata}\PirateDownloadManager'), True, True, True);
  end;
end;
