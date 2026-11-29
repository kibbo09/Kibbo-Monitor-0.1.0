; Compile with ISCC from Inno Setup 6.3 or newer.
; Pass /DPublishDir, /DOutputDir and /DAppVersion from Build-Distribution.ps1.
#ifndef PublishDir
#error PublishDir must point to the self-contained Windows x64 payload.
#endif
#ifndef OutputDir
#error OutputDir must point to the distribution output directory.
#endif
#ifndef AppVersion
#error AppVersion must match the published application version.
#endif

#define AppName "Kibbo Monitor"
#define AppExe "KibboMonitor.App.exe"
#define PayloadPath AddBackslash(PublishDir)
#ifnexist PayloadPath + AppExe
#error The Windows x64 payload must contain KibboMonitor.App.exe.
#endif

[Setup]
AppId={{49A5A239-9CFB-4D3E-8686-A4B3F02DE45E}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Kibbo
DefaultDirName={code:DefaultInstallDirectory}
DefaultGroupName={#AppName}
AllowNoIcons=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.19041
SetupIconFile=..\assets\kibbo.ico
UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}
VersionInfoVersion={#AppVersion}
VersionInfoProductVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoCompany=Kibbo
VersionInfoDescription=Kibbo Monitor Setup
OutputDir={#OutputDir}
OutputBaseFilename=KibboMonitor-Setup
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
AppMutex=Local\KibboMonitor
SetupMutex=Local\KibboMonitor-Setup
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Only the published program files are managed by Setup and Uninstall.
Source: "{#PayloadPath}*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: postinstall nowait skipifsilent unchecked

[Code]
function DefaultInstallDirectory(Param: String): String;
var
  LocalData: String;
begin
  Result := ExpandConstant('{param:DIR|}');
  if Result <> '' then
    Exit;

  LocalData := GetEnv('LOCALAPPDATA');
  if LocalData = '' then
    LocalData := ExpandConstant('{localappdata}');
  Result := AddBackslash(LocalData) + 'Programs\{#AppName}';
end;
