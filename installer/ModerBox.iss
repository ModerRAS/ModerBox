; Inno Setup script for ModerBox
; Build with: iscc installer\ModerBox.iss /DMyAppVersion=2026.12.197 /DMyChannel=nightly /DMyPublishDir=<publish dir> /DMyOutputDir=<output dir>

#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif
#ifndef MyChannel
  #define MyChannel "nightly"
#endif
#ifndef MyPublishDir
  #define MyPublishDir "..\publish-normal"
#endif
#ifndef MyOutputDir
  #define MyOutputDir "..\dist"
#endif

#define MyAppName "ModerBox"
#define MyAppPublisher "ModerRAS"
#define MyAppURL "https://github.com/ModerRAS/ModerBox"
#define MyAppExeName "ModerBox.exe"

[Setup]
AppId={{C8B3F2D1-6A1E-4B6A-AFA2-8E5D4F0C9D31}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}/releases
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductVersion={#MyAppVersion}.0
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir={#MyOutputDir}
OutputBaseFilename=ModerBox-{#MyAppVersion}-{#MyChannel}-win-x64-Setup
SetupIconFile=..\ModerBox\Assets\avalonia-logo.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=6.2
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#MyPublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\{#MyAppName}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent
