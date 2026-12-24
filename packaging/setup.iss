[Setup]
AppId={{C8112879-90C5-432D-B284-4B4614849789}
AppName=Winquora
#define WsmVersion "1.1.0"
AppVersion={#WsmVersion}
VersionInfoVersion=1.1.0.0
VersionInfoProductTextVersion={#WsmVersion}
AppVerName=Winquora {#WsmVersion}
VersionInfoProductName=Winquora
SetupIconFile=..\branding\Winquora.ico
DefaultDirName={commonpf64}\Windows Setup Manager
DefaultGroupName=Windows Setup Manager
PrivilegesRequired=admin
UsePreviousAppDir=no
DisableDirPage=yes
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
#ifdef SignedBuild
Source: "..\build\Wsm.Update-{#WsmVersion}.exe"; DestDir: "{app}"; Flags: onlyifdoesntexist
#endif
Source: "..\build\extractor\*"; DestDir: "{app}\extractor"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\build\Wsm.DriverHost.exe"; DestDir: "{commonpf64}\Windows Setup Manager"; Flags: ignoreversion
Source: "..\build\WindowsSetupManager.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.en.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\branding\Winquora.png"; DestDir: "{app}\branding"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{group}\Winquora"; Filename: "{app}\WindowsSetupManager.exe"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if CompareText(ExpandFileName(ExpandConstant('{app}')), ExpandConstant('{commonpf64}\Windows Setup Manager')) <> 0 then
    Result := 'Install Winquora in the existing fixed Program Files directory.'
  else
    Result := '';
end;
