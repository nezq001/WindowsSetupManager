$ErrorActionPreference='Stop'
Confirm-LabGuest
$os=Get-CimInstance Win32_OperatingSystem
Write-Lab "WINDOWS $($os.Caption) build=$($os.BuildNumber) $env:PROCESSOR_ARCHITECTURE SecureBoot TPM"
$setup=Join-Path $PSScriptRoot 'Winluma-Setup.exe'
$zip=Join-Path $PSScriptRoot 'portable.zip'
if((Get-FileHash $setup).Hash -ne 'b44645c81fdd4ba8ea34a1cb3aad6c70583a25e7f5b9b7b9d615910b9a59f01c' -or
   (Get-FileHash $zip).Hash -ne '71508339d756804a086c6880eacf53e5523bc37e2f2de91acbf5328c4470a208'){throw 'Release SHA256 mismatch'}
Write-Lab 'SHA256 Setup and Portable OK'
Expand-Archive $zip C:\Portable
$portable='C:\Portable\WindowsSetupManager.exe'
$proc=Start-Process $setup -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-' -Wait -PassThru
if($proc.ExitCode -or (Get-Item $app).VersionInfo.ProductVersion -ne '1.2.0' -or (Get-FileHash $app).Hash -ne (Get-FileHash $portable).Hash){throw 'Installed version mismatch'}

# Bring up the disposable VM adapter only after Windows setup has finished.
pnputil.exe /add-driver "$PSScriptRoot\new\netkvm.inf" /install
if($LASTEXITCODE){throw "VM NIC $LASTEXITCODE"}
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
for($i=0;$i -lt 8;$i++){
    try {
        $latest=Invoke-RestMethod 'https://api.github.com/repositories/1509151846/releases/latest' -UserAgent 'Winluma/1.2.0' -MaximumRedirection 0 -TimeoutSec 15
        break
    } catch {
        $response=$_.Exception.Response
        if($response -and [int]$response.StatusCode -in 403,429){
            $left=$response.Headers['X-RateLimit-Remaining']
            $reset=$response.Headers['X-RateLimit-Reset']
            Write-Lab "GitHub rejected API request remaining=$left reset=$reset"
            $delay=[long]$reset-[DateTimeOffset]::UtcNow.ToUnixTimeSeconds()+5
            if($left -ne '0' -or $delay -lt 1 -or $delay -gt 1100){throw}
            Start-Sleep -Seconds $delay
        } else { Write-Lab $_.Exception.Message; Start-Sleep 5 }
    }
}
if($latest.html_url -cne 'https://github.com/nezq001/Winluma/releases/tag/v1.2.0'){throw 'Expected v1.2.0 as latest stable'}
Write-Lab "API $($latest.html_url)"
$key='HKCU:\Software\WindowsSetupManager\UI'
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
Write-Lab 'WINLUMA-LAB PASS DISCOVERY-120'
