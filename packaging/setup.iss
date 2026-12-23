[Setup]
AppId={{C8112879-90C5-432D-B284-4B4614849789}
AppName=Windows Setup Manager
#define WsmVersion "0.1.0-alpha.1"
AppVersion={#WsmVersion}
VersionInfoVersion=0.1.0.0
VersionInfoProductTextVersion={#WsmVersion}
AppVerName=Windows Setup Manager {#WsmVersion}
DefaultDirName={localappdata}\Programs\Windows Setup Manager
DefaultGroupName=Windows Setup Manager
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputDir=..\dist
OutputBaseFilename=WindowsSetupManager-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\WindowsSetupManager.exe
[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
[Files]
Source: "..\build\WindowsSetupManager.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{group}\Windows Setup Manager"; Filename: "{app}\WindowsSetupManager.exe"
