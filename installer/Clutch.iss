#define MyAppName "Clutch"

#ifndef MyAppVersion
#error MyAppVersion must be supplied by the release workflow or installer build script.
#endif

#define MyAppPublisher "ponkis"
#define MyAppURL "https://github.com/ponkis/clutch"
#define MyAppExeName "Clutch.exe"

#ifndef MyPublishDir
#error MyPublishDir must be supplied by the release workflow or installer build script.
#endif

[Setup]
AppId={{7E4B6C91-3A5D-4F18-9C82-2F1E6A4D8B30}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\out\installer
OutputBaseFilename=ClutchSetup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
SetupIconFile=..\desktop\Assets\Clutch.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Excludes: "clutch_shell.dll"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#MyPublishDir}\clutch_shell.dll"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; AppUserModelID: "ponkis.Clutch"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[UninstallDelete]
Type: filesandordirs; Name: "{app}"

[Registry]
Root: HKCU; Subkey: "Software\Classes\*\shell\Clutch.Share"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Clutch.Share"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Drive\shell\Clutch.Share"; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "Clutch"; Flags: dontcreatekey uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; ValueName: "Clutch"; Flags: dontcreatekey uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\ponkis.Clutch"; Flags: dontcreatekey uninsdeletekey

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#MyAppExeName}"; Flags: nowait runasoriginaluser; Check: RestartApp
Filename: "{app}\{#MyAppExeName}"; Parameters: "--startup"; Flags: nowait runasoriginaluser; Check: RestartInTray

[Code]
function RestartApp: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:CLUTCHRESTART|}') = 'app');
end;

function RestartInTray: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:CLUTCHRESTART|}') = 'tray');
end;
