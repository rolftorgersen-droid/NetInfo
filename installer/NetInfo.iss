; =====================================================================
;  NetInfo – installationsprogram (Inno Setup 6)
;  Versionen skickas in från bygget: ISCC /DMyAppVersion=1.0.1 NetInfo.iss
;  Programfilerna förväntas i ..\publish-installer (self-contained, kräver inte .NET).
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

[UninstallDelete]
; Cache för tillverkaruppslag och ikonkopia
Type: filesandordirs; Name: "{localappdata}\NetInfo"
