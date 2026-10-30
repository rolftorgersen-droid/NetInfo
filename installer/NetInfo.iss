; =====================================================================
;  NetInfo – installationsprogram (Inno Setup 6)
;  Versionen skickas in från bygget: ISCC /DMyAppVersion=1.0.1 NetInfo.iss
;  Programfilerna förväntas i ..\publish-installer (kräver .NET 10 Desktop Runtime, som hämtas
;  automatiskt från Microsoft under installationen om den saknas).
; =====================================================================

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif

#define MyAppName "NetInfo"
#define MyAppPublisher "Rolf Torgersen"
#define MyAppURL "https://github.com/rolftorgersen-droid/NetInfo"
#define MyAppExeName "NetInfo.exe"

[Setup]
AppId={{C359A5CC-9F42-4028-B2C8-3D772621DB11}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}/releases
VersionInfoVersion={#MyAppVersion}
VersionInfoDescription={#MyAppName} installationsprogram
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
; Installera för alla användare som standard, men tillåt "bara för mig" utan administratör.
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\installer-output
OutputBaseFilename=NetInfo-Setup-{#MyAppVersion}
SetupIconFile=..\src\NetInfo\Assets\NetInfo.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} {#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
CloseApplications=yes
RestartApplications=no

[Languages]
; Svenska följer med Inno Setup i nyare versioner; annars hämtar bygget filen till installer\Swedish.isl.
#if FileExists(AddBackslash(CompilerPath) + "Languages\Swedish.isl")
Name: "swedish"; MessagesFile: "compiler:Languages\Swedish.isl"
#elif FileExists(AddBackslash(SourcePath) + "Swedish.isl")
Name: "swedish"; MessagesFile: "Swedish.isl"
#else
Name: "english"; MessagesFile: "compiler:Default.isl"
#endif

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish-installer\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\Avinstallera {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  RuntimeUrl = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe';

var
  DownloadPage: TDownloadWizardPage;

{ Finns .NET 10 Desktop Runtime (x64)? }
function HasDesktopRuntime: Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), FindRec) then
  begin
    try
      repeat
        if FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0 then
          Result := True;
      until Result or not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), 'Hämtar .NET 10 Desktop Runtime från Microsoft…', nil);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ResultCode: Integer;
begin
  Result := True;
  if (CurPageID = wpReady) and not HasDesktopRuntime then
  begin
    DownloadPage.Clear;
    DownloadPage.Add(RuntimeUrl, 'windowsdesktop-runtime-10-x64.exe', '');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
        DownloadPage.SetText('Installerar .NET 10 Desktop Runtime…', 'Det kan ta en minut.');
        if not Exec(ExpandConstant('{tmp}\windowsdesktop-runtime-10-x64.exe'), '/install /quiet /norestart', '', SW_SHOW, ewWaitUntilTerminated, ResultCode)
           or not ((ResultCode = 0) or (ResultCode = 3010) or (ResultCode = 1638)) then
        begin
          MsgBox('.NET 10 Desktop Runtime kunde inte installeras (kod ' + IntToStr(ResultCode) + ').' + #13#10 +
                 'Installera den från https://dotnet.microsoft.com/download/dotnet/10.0 och kör sedan installationen igen.', mbError, MB_OK);
          Result := False;
        end;
      except
        MsgBox('Kunde inte hämta .NET 10 Desktop Runtime:' + #13#10 + GetExceptionMessage + #13#10#13#10 +
               'Kontrollera internetanslutningen, eller installera den från https://dotnet.microsoft.com/download/dotnet/10.0.', mbError, MB_OK);
        Result := False;
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

[UninstallDelete]
; Cache för tillverkaruppslag och ikonkopia
Type: filesandordirs; Name: "{localappdata}\NetInfo"
