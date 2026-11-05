; =====================================================================
;  Installationsprogram för NetInfo (Inno Setup 6)
;  Byggs automatiskt av GitHub Actions. Versionen skickas in med
;  /DAppVersion=x.y.z och läses från Directory.Build.props.
;  Programmet är fristående – .NET behöver inte vara installerat.
; =====================================================================

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\publish-installer"
#endif

#define AppName "NetInfo"
#define AppExe "NetInfo.exe"
#define AppUrl "https://rolfit.se/program/netinfo/"
#define AppId "{C359A5CC-9F42-4028-B2C8-3D772621DB11}"

[Setup]
AppId={{#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Rolf Torgersen
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}
AppUpdatesURL={#AppUrl}
; Installeras för den egna användaren – inga administratörsrättigheter behövs, och
; uppdateringar inifrån programmet kan installeras utan att Windows frågar om behörighet.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
UsePreviousPrivileges=no
UsePreviousAppDir=yes
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
SetupIconFile=..\src\NetInfo\Assets\NetInfo.ico
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\installer-output
OutputBaseFilename=NetInfo-Setup-{#AppVersion}
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription={#AppName} installationsprogram

[Languages]
; Svenska följer med Inno Setup sedan version 6.3 (annars hämtas filen vid bygget).
#ifexist "Swedish.isl"
Name: "swedish"; MessagesFile: "Swedish.isl"
#elif FileExists(AddBackslash(CompilerPath) + "Languages\Swedish.isl")
Name: "swedish"; MessagesFile: "compiler:Languages\Swedish.isl"
#else
Name: "english"; MessagesFile: "compiler:Default.isl"
#endif

[CustomMessages]
DesktopIcon=Skapa en genväg på skrivbordet
Extra=Extra:
LaunchApp=Starta NetInfo nu

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:Extra}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent
; Uppdatering inifrån programmet (tyst installation): starta NetInfo igen när den är klar.
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: WizardSilent

[UninstallDelete]
; Inställningar, historik, signalvandring och cache.
Type: filesandordirs; Name: "{localappdata}\NetInfo"

[Code]
const
  OldKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#AppId}_is1';

{ Version 1.0.x installerades för alla användare (i Program Files). Den tas bort först,
  så att det inte finns två NetInfo på datorn. Kräver en gång att Windows frågar om behörighet. }
function RemoveOldAllUsersVersion: Boolean;
var
  Uninstall: String;
  Code: Integer;
begin
  Result := True;
  if not RegQueryStringValue(HKLM64, OldKey, 'UninstallString', Uninstall) then
    if not RegQueryStringValue(HKLM32, OldKey, 'UninstallString', Uninstall) then
      Exit;
  Uninstall := RemoveQuotes(Uninstall);
  if not FileExists(Uninstall) then Exit;
  if not WizardSilent then
    MsgBox('En äldre version av NetInfo är installerad för alla användare. Den tas bort först – Windows kan fråga om behörighet.' + #13#10#13#10 +
           'Därefter installeras NetInfo för dig och kan uppdatera sig själv.', mbInformation, MB_OK);
  if not ShellExec('runas', Uninstall, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, Code) then
  begin
    if not WizardSilent then
      MsgBox('Den äldre versionen kunde inte tas bort automatiskt. Avinstallera den via Inställningar → Appar och kör installationen igen.', mbError, MB_OK);
    Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not RemoveOldAllUsersVersion then
    Result := 'En äldre version av NetInfo behöver avinstalleras först.';
end;
