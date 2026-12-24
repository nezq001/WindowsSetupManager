$ErrorActionPreference='Stop'
Confirm-LabGuest
$install=Split-Path $app
$key='HKCU:\Software\WindowsSetupManager\UI'
$data=Join-Path $env:LOCALAPPDATA 'WindowsSetupManager'
$fixture=Join-Path $data 'upgrade-check.txt'
function Test-ProfileTransfer([string]$operation) {
    $scriptBlock={
        $ErrorActionPreference='Stop'
        $file=Join-Path $env:ProgramFiles 'Windows Setup Manager\WindowsSetupManager.exe'
        [void][Reflection.Assembly]::LoadFrom($file)
        if($env:WINLUMA_PROFILE_TEST -eq 'create'){
            [void][Wsm.ProfileLibrary]::Save('Upgrade fixture',[string[]]@('extensions','hidden'),$null)
        }
        $matchesFound=@([Wsm.ProfileLibrary]::List() | Where-Object Name -eq 'Upgrade fixture')
        if($matchesFound.Count -ne 1 -or (($matchesFound[0].Settings | Sort-Object) -join ',') -ne 'extensions,hidden'){exit 1}
        exit 0
    }
    $env:WINLUMA_PROFILE_TEST=$operation
    & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -Command $scriptBlock
    if($LASTEXITCODE){throw "Saved profile check failed $operation"}
    Write-Lab "Saved profile verified $operation"
}
function Install-Version($path,$v) {
    if((Get-Item $path).VersionInfo.ProductVersion.Trim() -cne $v){throw 'Setup version mismatch'}
    $proc=Start-Process -FilePath $path -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-' -Wait -PassThru
    if($proc.ExitCode -ne 0){throw "Setup exit $($proc.ExitCode)"}
    foreach($file in @($app,$broker)){
        if((Get-Item $file).VersionInfo.ProductVersion -cne $v){throw "Installed version mismatch $file"}
    }
    $entries=@(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object DisplayName -match '^Win(quora|luma)')
    if($entries.Count -ne 1 -or $entries[0].DisplayVersion -ne $v){throw "Unexpected registration $($entries.DisplayName) $($entries.DisplayVersion)"}
    Write-Lab "SETUP $v exit=0 one uninstall entry"
    Test-OfflineLaunch $app
}
if(Test-Path $install){throw 'Not a clean guest'}
$previous=Join-Path $PSScriptRoot 'previous.exe'
$mode=if(Test-Path $previous){'upgrade'}else{'clean'}
Write-Lab "WINDOWS $((Get-CimInstance Win32_OperatingSystem).Caption) build=$((Get-CimInstance Win32_OperatingSystem).BuildNumber) $env:PROCESSOR_ARCHITECTURE $mode"
if($mode -eq 'upgrade'){
    if((Get-FileHash $previous).Hash -ne 'c0b8c9e4e4b7bf31e4858e2d8aaac3fdcfafc464ab1e1ab951c6b4b4183e538d'){throw 'Invalid baseline'}
    Install-Version $previous '1.1.0'
    New-Item -Path $key -Force | Out-Null
    Set-ItemProperty $key Language en
    Set-ItemProperty $key Theme light
    New-ItemProperty $key -Name CheckDays -PropertyType QWord -Value 0 -Force | Out-Null
    Test-ProfileTransfer create
    New-Item -ItemType Directory $data -Force | Out-Null
    [IO.File]::WriteAllText($fixture,'preserve me')
}
$setup=Join-Path $PSScriptRoot 'Winluma-Setup.exe'
$zip=Join-Path $PSScriptRoot 'portable.zip'
Write-Lab "SETUP SHA256 $((Get-FileHash $setup).Hash)"
Write-Lab "PORTABLE SHA256 $((Get-FileHash $zip).Hash)"
if((Get-FileHash $setup).Hash -ne 'b44645c81fdd4ba8ea34a1cb3aad6c70583a25e7f5b9b7b9d615910b9a59f01c' -or (Get-FileHash $zip).Hash -ne '71508339d756804a086c6880eacf53e5523bc37e2f2de91acbf5328c4470a208'){throw 'Guest package mismatch'}
Install-Version $setup '1.2.0'
$menu=[Environment]::GetFolderPath('CommonPrograms')
if((Test-Path "$menu\Windows Setup Manager\Winquora.lnk") -or !(Test-Path "$menu\Winluma\Winluma.lnk")){throw 'Shortcut migration failed'}
if((Get-Item $app).VersionInfo.ProductName -ne 'Winluma'){throw 'Wrong product name'}
Write-Lab 'Winluma product identity and Start menu verified'
Expand-Archive $zip 'C:\Portable'
$portable='C:\Portable\WindowsSetupManager.exe'
if((Get-FileHash $portable).Hash -ne (Get-FileHash $app).Hash -or (Test-Path 'C:\Portable\Wsm.DriverHost.exe')){throw 'Portable contents mismatch'}
Test-OfflineLaunch $portable
if($mode -eq 'upgrade'){
    Test-ProfileTransfer read
    $prefs=Get-ItemProperty $key
    if($prefs.CheckDays -ne 0){throw 'Lost update preference'}
    if($prefs.Language -ne 'en' -or $prefs.Theme -ne 'light' -or [IO.File]::ReadAllText($fixture) -ne 'preserve me'){throw 'Lost preferences'}
    Write-Lab 'PRESERVED language theme and local file'
}
Write-Lab "WINLUMA-LAB PASS PUBLISHED-120-$mode"
