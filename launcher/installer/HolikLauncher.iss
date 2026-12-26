#define MyAppName "HolikLauncher"
#define MyAppPublisher "HolikMod"

#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif

#ifndef PublishDir
  #define PublishDir "artifacts\\HolikLauncher-win-x64"
#endif

#ifndef OutputDir
  #define OutputDir "artifacts\\installer"
#endif

[Setup]
AppId={{A4F6F79D-31E0-4DA6-9F23-8D16B730A4A1}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\\Programs\\HolikLauncher
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
CloseApplications=yes
RestartApplications=no
OutputDir={#OutputDir}
OutputBaseFilename=HolikLauncher-Setup
SetupIconFile={#PublishDir}\\HolikLauncher.ico
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\\HolikLauncher.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
VersionInfoVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoCompany={#MyAppPublisher}

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительные ярлыки:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\\HolikLauncher.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\\HolikLauncher"; Filename: "{app}\\HolikLauncher.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\\HolikLauncher"; Filename: "{app}\\HolikLauncher.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\\HolikLauncher.exe"; Description: "Запустить HolikLauncher"; Flags: nowait postinstall skipifsilent
