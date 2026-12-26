; Build from a verified self-contained portable binary. See docs/功能与开发参考.md.
#ifndef AppVersion
  #error Pass the product version with /DAppVersion=x.y.z
#endif
#define PackageName "PhotoVault-v" + AppVersion + "-win-x64"
#define Portable "..\dist\packages\" + PackageName + "-Portable.exe"
#define Translation "..\archives\inno\ChineseSimplified.isl"
#if GetVersionNumbersString(SourcePath + Portable) != AppVersion + ".0"
  #error Portable file version does not match the requested release
#endif

[Setup]
AppId=shecong.PhotoVault
AppName=光屿相册
AppVersion={#AppVersion}
AppVerName=光屿相册 {#AppVersion}
AppPublisher=shecong
AppPublisherURL=https://github.com/shecong/PhotoVault
AppSupportURL=https://github.com/shecong/PhotoVault/issues
AppUpdatesURL=https://github.com/shecong/PhotoVault/releases/latest
VersionInfoVersion={#AppVersion}.0
VersionInfoDescription=光屿相册安装程序
VersionInfoProductName=PhotoVault
DefaultDirName={localappdata}\Programs\PhotoVault
DisableProgramGroupPage=yes
DisableDirPage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
AppMutex=Local\PhotoVault.Desktop
UninstallDisplayIcon={app}\PhotoVault.exe
SetupIconFile=..\PhotoVault\Assets\PhotoVault.ico
OutputDir=..\dist\packages
OutputBaseFilename={#PackageName}-Setup
Compression=none
WizardStyle=modern

[Languages]
#if FileExists(SourcePath + Translation)
Name: "zhcn"; MessagesFile: "{#Translation}"
#endif
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#Portable}"; DestDir: "{app}"; DestName: "PhotoVault.exe"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\光屿相册"; Filename: "{app}\PhotoVault.exe"
Name: "{autodesktop}\光屿相册"; Filename: "{app}\PhotoVault.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\PhotoVault.exe"; Description: "{cm:LaunchProgram,光屿相册}"; Flags: nowait postinstall skipifsilent
