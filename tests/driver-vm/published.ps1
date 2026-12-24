$ErrorActionPreference='Stop'
Confirm-LabGuest
$install=Split-Path $app
$key='HKCU:\Software\WindowsSetupManager\UI'
$data=Join-Path $env:LOCALAPPDATA 'WindowsSetupManager'
$fixture=Join-Path $data 'upgrade-check.txt'
function Install-Version($path,$v) {
    if((Get-Item $path).VersionInfo.ProductVersion.Trim() -cne $v){throw 'Setup version mismatch'}
    $proc=Start-Process -FilePath $path -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-' -Wait -PassThru
    if($proc.ExitCode -ne 0){throw "Setup exit $($proc.ExitCode)"}
    foreach($file in @($app,$broker)){
        if((Get-Item $file).VersionInfo.ProductVersion -cne $v){throw "Installed version mismatch $file"}
    }
    $entries=@(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object DisplayName -like 'Winquora*')
    if($entries.Count -ne 1 -or $entries[0].DisplayVersion -ne $v){throw "Unexpected registration $($entries.DisplayName) $($entries.DisplayVersion)"}
    Write-Lab "SETUP $v exit=0 one uninstall entry"
    Test-OfflineLaunch $app
}
if(Test-Path $install){throw 'Not a clean guest'}
$previous=Join-Path $PSScriptRoot 'previous.exe'
$mode=if(Test-Path $previous){'upgrade'}else{'clean'}
Write-Lab "WINDOWS $((Get-CimInstance Win32_OperatingSystem).Caption) build=$((Get-CimInstance Win32_OperatingSystem).BuildNumber) $env:PROCESSOR_ARCHITECTURE $mode"
if($mode -eq 'upgrade'){
    Install-Version $previous '1.0.0'
    New-Item -Path $key -Force | Out-Null
    Set-ItemProperty $key Language en
    Set-ItemProperty $key Theme light
    New-Item -ItemType Directory $data -Force | Out-Null
    [IO.File]::WriteAllText($fixture,'preserve me')
}
$setup=Join-Path $PSScriptRoot 'Winluma-Setup.exe'
$zip=Join-Path $PSScriptRoot 'portable.zip'
Write-Lab "SETUP SHA256 $((Get-FileHash $setup).Hash)"
Write-Lab "PORTABLE SHA256 $((Get-FileHash $zip).Hash)"
Install-Version $setup '1.1.0'
Expand-Archive $zip 'C:\Portable'
$portable='C:\Portable\WindowsSetupManager.exe'
if((Get-FileHash $portable).Hash -ne (Get-FileHash $app).Hash -or (Test-Path 'C:\Portable\Wsm.DriverHost.exe')){throw 'Portable contents mismatch'}
Test-OfflineLaunch $portable
if($mode -eq 'upgrade'){
    $prefs=Get-ItemProperty $key
    if($prefs.Language -ne 'en' -or $prefs.Theme -ne 'light' -or [IO.File]::ReadAllText($fixture) -ne 'preserve me'){throw 'Lost preferences'}
    Write-Lab 'PRESERVED language theme and local file'
}
Write-Lab "WINLUMA-LAB PASS PUBLISHED-110-$mode"
