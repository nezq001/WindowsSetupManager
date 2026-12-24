[Setup]
AppId={{C8112879-90C5-432D-B284-4B4614849789}
AppName=Winluma
#define WsmVersion "1.2.1"
AppVersion={#WsmVersion}
VersionInfoVersion=1.2.1.0
VersionInfoProductTextVersion={#WsmVersion}
AppVerName=Winluma {#WsmVersion}
VersionInfoProductName=Winluma
SetupIconFile=..\branding\Winluma.ico
DefaultDirName={commonpf64}\Windows Setup Manager
DefaultGroupName=Winluma
UsePreviousGroup=no
VersionInfoDescription=Winluma Setup
PrivilegesRequired=admin
UsePreviousAppDir=no
DisableDirPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
OutputDir=..\dist
OutputBaseFilename=Winluma-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\WindowsSetupManager.exe
[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
[InstallDelete]
; Remove only the previous installer's obsolete, product-specific files.
Type: files; Name: "{commonprograms}\Windows Setup Manager\Winquora.lnk"
Type: dirifempty; Name: "{commonprograms}\Windows Setup Manager"
Type: files; Name: "{app}\branding\Winquora.png"
[Files]
#ifdef SignedBuild
Source: "..\build\Wsm.Update-{#WsmVersion}.exe"; DestDir: "{app}"; Flags: onlyifdoesntexist
#endif
Source: "..\build\extractor\*"; DestDir: "{app}\extractor"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\build\Wsm.DriverHost.exe"; DestDir: "{commonpf64}\Windows Setup Manager"; Flags: ignoreversion
Source: "..\build\WindowsSetupManager.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.en.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\branding\Winluma.png"; DestDir: "{app}\branding"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{commondesktop}\Winluma"; Filename: "{app}\WindowsSetupManager.exe"; Tasks: desktopicon
Name: "{group}\Winluma"; Filename: "{app}\WindowsSetupManager.exe"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if CompareText(ExpandFileName(ExpandConstant('{app}')), ExpandConstant('{commonpf64}\Windows Setup Manager')) <> 0 then
    Result := 'Install Winluma in the existing fixed Program Files directory.'
  else
    Result := '';
end;
