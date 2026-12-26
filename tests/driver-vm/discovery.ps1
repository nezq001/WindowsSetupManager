$ErrorActionPreference='Stop'
Confirm-LabGuest
$os=Get-CimInstance Win32_OperatingSystem
Write-Lab "WINDOWS $($os.Caption) build=$($os.BuildNumber) $env:PROCESSOR_ARCHITECTURE SecureBoot TPM"
$setup=Join-Path $PSScriptRoot 'Winluma-Setup.exe'
$zip=Join-Path $PSScriptRoot 'portable.zip'
$candidate=Test-Path "$PSScriptRoot\candidate.txt"
$previous=Join-Path $PSScriptRoot 'previous.exe'
$upgrade=Test-Path $previous
$patch122=Test-Path "$PSScriptRoot\patch122.txt"
$version=if($patch122){'1.2.2'}elseif($candidate){'1.2.1'}else{'1.2.0'}
$key='HKCU:\Software\WindowsSetupManager\UI'
function Assert-Package($path,$expected){
    if((Get-FileHash $path).Hash -ne $expected){throw "SHA256 mismatch $path"}
}
if($candidate){
    $hashes=@(Get-Content "$PSScriptRoot\candidate.txt")
    if($hashes.Count -ne 2){throw 'Missing checksums'}
    foreach($pair in @(@($setup,'Winluma-Setup-x64.exe'),@($zip,'Winluma-Portable-x64.zip'))){
        $line=@($hashes | Where-Object {$_.EndsWith('  '+$pair[1])})
        if($line.Count -ne 1 -or $line[0] -notmatch '^([0-9a-f]{64})  '){throw 'Invalid checksum list'}
        Assert-Package $pair[0] $Matches[1]
        Write-Lab "SHA256 $($pair[1]) $($Matches[1])"
    }
}else{
    Assert-Package $setup 'b44645c81fdd4ba8ea34a1cb3aad6c70583a25e7f5b9b7b9d615910b9a59f01c'
    Assert-Package $zip '71508339d756804a086c6880eacf53e5523bc37e2f2de91acbf5328c4470a208'
}
function Install-PackageUnderTest($path,$expected){
    $proc=Start-Process $path -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-' -Wait -PassThru
    if($proc.ExitCode){throw "Setup exit $($proc.ExitCode)"}
    foreach($file in @($app,$broker)){
        if((Get-Item $file).VersionInfo.ProductVersion -ne $expected){throw "Wrong version $file"}
    }
    $entries=@(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object DisplayName -match '^Win(quora|luma)')
    if($entries.Count -ne 1 -or $entries[0].DisplayVersion -ne $expected){throw 'Unexpected uninstall registration'}
    Write-Lab "SETUP $expected exit=0 UI and broker OK one uninstall entry"
}
function Test-Window($exe){
    $proc=Start-Process $exe -WorkingDirectory (Split-Path $exe) -PassThru
    for($i=0;$i -lt 90;$i++){
        Start-Sleep 1
        $proc.Refresh()
        if($proc.HasExited){throw "Unexpected exit $exe"}
        if($proc.MainWindowHandle -ne [IntPtr]::Zero -and $proc.Responding){break}
    }
    Start-Sleep 3
    if($i -ge 90 -or !$proc.CloseMainWindow() -or !$proc.WaitForExit(20000) -or $proc.ExitCode){throw "Window failed $exe"}
    Write-Lab "WINDOW responsive exit=0 $exe"
}
if(Test-Path $app){throw 'Expected a clean Windows image'}
Expand-Archive $zip C:\Portable
$portable='C:\Portable\WindowsSetupManager.exe'
if((Get-Item $portable).VersionInfo.ProductVersion -ne $version -or (Test-Path C:\Portable\Wsm.DriverHost.exe)){throw 'Invalid portable package'}
if($upgrade){
    if($patch122){
        Assert-Package $previous 'e49b9203d9d2e6249aff581ece980815452a6607a4b83c4410b15ca19ca38a7d'
        Install-PackageUnderTest $previous '1.2.1'
    }else{
        Assert-Package $previous 'b44645c81fdd4ba8ea34a1cb3aad6c70583a25e7f5b9b7b9d615910b9a59f01c'
        Install-PackageUnderTest $previous '1.2.0'
    }
    Test-Window $app
    New-Item $key -Force | Out-Null
    Set-ItemProperty $key Language en
    Set-ItemProperty $key Theme light
    $values=@{Beta=1;CheckDays=7;LastStable=[datetime]::UtcNow.AddDays(-2).Ticks;LastBeta=[datetime]::UtcNow.AddDays(-1).Ticks}
    foreach($name in $values.Keys){New-ItemProperty $key -Name $name -Value $values[$name] -PropertyType QWord -Force | Out-Null}
    $folder=Join-Path $env:LOCALAPPDATA WindowsSetupManager
    New-Item $folder -ItemType Directory -Force | Out-Null
    $fixture=Join-Path $folder 'upgrade-sentinel.txt'
    Set-Content $fixture 'winluma-upgrade'
}else{
    Test-Window $portable
    if(Test-Path $app){throw 'Portable installed an application'}
}
Install-PackageUnderTest $setup $version
if((Get-FileHash $app).Hash -ne (Get-FileHash $portable).Hash){throw 'Package binaries differ'}
if($upgrade){
    Test-Window $app
    $prefs=Get-ItemProperty $key
    foreach($name in $values.Keys){if($prefs.$name -ne $values[$name]){throw "Lost $name"}}
    if($prefs.Language -ne 'en' -or $prefs.Theme -ne 'light' -or (Get-Content $fixture) -ne 'winluma-upgrade'){throw 'Lost preferences or local data'}
    Write-Lab 'PRESERVED language theme channel interval LastStable LastBeta and local fixture'
    Write-Lab ("WINLUMA-LAB PASS UPGRADE-"+$version.Replace('.',''))
    return
}
if($patch122){
    $assembly=[Reflection.Assembly]::LoadFrom($portable)
    $type=$assembly.GetType('Wsm.SystemEngine',$true)
    $probe=$type.GetMethod('CheckWinGet',[Reflection.BindingFlags]'NonPublic,Static')
    $result=$probe.Invoke($null,[object[]]@($true))
    if($result.StartsWith('WinGet ')){Write-Lab 'WINGET verified source'}
    elseif($result.StartsWith('Could not verify WinGet.')){Write-Lab 'WINGET unavailable with diagnostic'}
    else{throw 'Unexpected preflight result'}
}
# Bring up the disposable VM adapter only after Windows setup has finished.
pnputil.exe /add-driver "$PSScriptRoot\new\netkvm.inf" /install
if($LASTEXITCODE){throw "VM NIC $LASTEXITCODE"}
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
$latest=$null
for($i=0;$i -lt 12;$i++){
    try {
        $latest=Invoke-RestMethod 'https://api.github.com/repositories/1509151846/releases/latest' -UserAgent "Winluma/$version" -MaximumRedirection 0 -TimeoutSec 15
        break
    } catch {
        $response=$_.Exception.Response
        if($response -and [int]$response.StatusCode -in 403,429){
            $left=$response.Headers['X-RateLimit-Remaining']
            $reset=$response.Headers['X-RateLimit-Reset']
            Write-Lab "GitHub rejected API request remaining=$left reset=$reset"
            $delay=[long]$reset-[DateTimeOffset]::UtcNow.ToUnixTimeSeconds()+5
            if($left -ne '0' -or $delay -lt 1 -or $delay -gt 3610){throw}
            Start-Sleep -Seconds $delay
        } else { Write-Lab $_.Exception.Message; Start-Sleep 5 }
    }
}
if(!$latest){throw 'GitHub API was unreachable after retrying'}
if($latest.tag_name -notin @('v1.2.0','v1.2.1',"v$version") -or $latest.html_url -cne "https://github.com/nezq001/Winluma/releases/tag/$($latest.tag_name)"){throw 'Unexpected release URL'}
Write-Lab "API $($latest.html_url)"
New-Item $key -Force | Out-Null
function Set-Preference($name,$value){
    New-ItemProperty $key -Name $name -PropertyType QWord -Value $value -Force | Out-Null
}
Set-Preference CheckDays 1
foreach($exe in @($app,$portable)){
    $package=if($exe -eq $app){'Setup'}else{'Portable'}
    $engine=[Reflection.Assembly]::LoadFile($exe).GetType('Wsm.ReleaseEngine',$true)
    $check=$engine.GetMethod('Check',[Reflection.BindingFlags]'NonPublic,Static')
    foreach($beta in @($false,$true)){
        $channel,$other=if($beta){'LastBeta','LastStable'}else{'LastStable','LastBeta'}
        Set-Preference Beta ([int]$beta)
        Set-Preference LastBeta 0
        Set-Preference LastStable 0
        $start=[datetime]::UtcNow.Ticks
        $p=Start-Process $exe -WorkingDirectory (Split-Path $exe) -PassThru
        for($i=0;$i -lt 90;$i++){
            Start-Sleep 1
            $p.Refresh()
            if($p.HasExited){throw 'Unexpected exit'}
            $prefs=Get-ItemProperty $key
            if($prefs.$channel -ge $start -and $p.MainWindowHandle -ne [IntPtr]::Zero -and $p.Responding){break}
        }
        if($i -ge 90 -or $prefs.$other -ne 0 -or !$p.CloseMainWindow() -or !$p.WaitForExit(20000)){throw "$package $channel startup failed"}
        $arguments=[object[]]@($true,$beta,$null)
        $answer=$check.Invoke($null,$arguments)
        $expected=if($beta){'No newer release found.'}else{'You have the latest version.'}
        if($arguments[2] -or $answer -ne $expected){throw "Unexpected response $answer"}
        Write-Lab "PASS $package $channel=$($prefs.$channel) $other=0 $answer"
    }
}
Write-Lab ("WINLUMA-LAB PASS DISCOVERY-"+$version.Replace('.',''))
