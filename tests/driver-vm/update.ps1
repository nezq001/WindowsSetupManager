$ErrorActionPreference='Stop'
Confirm-UpdateEnvironment
$media=$PSScriptRoot
$lab='C:\WinlumaUpdateLab'
$install=Split-Path $app
$pref='HKCU:\Software\WindowsSetupManager\UI'
$os=Get-CimInstance Win32_OperatingSystem
Write-Lab "WINDOWS $($os.Caption) build=$($os.BuildNumber) native=$env:PROCESSOR_ARCHITECTURE"
function Get-LabPin($certificate) {
    $sha=[Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($certificate.RawData)).Replace('-','') } finally {$sha.Dispose()}
}
function Install-Lab($path,$options) {
    $p=Start-Process -FilePath $path -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- $options" -PassThru
    if(!$p.WaitForExit(180000) -or $p.ExitCode -ne 0){throw "Install $path failed $($p.ExitCode)"}
}
function Assert-Version($expected) {
    foreach($name in @('WindowsSetupManager.exe','Wsm.DriverHost.exe',"Wsm.Update-$expected.exe")){
        $file=Join-Path $install $name
        $sig=Get-AuthenticodeSignature -LiteralPath $file
        if($sig.Status -ne 'Valid' -or (Get-LabPin $sig.SignerCertificate) -ne $pins.PublisherPin -or
            (Get-Item $file).VersionInfo.ProductVersion -cne $expected){throw "Installed identity mismatch $name $expected"}
    }
    if((Get-ItemProperty $pref).Language -ne 'en'){throw 'Lost UI preference'}
    Write-Lab "VERIFIED installed $expected app, broker, helper, publisher and settings"
}
function Send-Response($path,$bytes) {
    $request=$server.GetContextAsync()
    if(!$request.Wait(90000)){throw "No request for $path"}
    $client=$request.Result
    $actual=$client.Request.Url.AbsolutePath
    Write-Lab "HTTPS $actual bytes=$($bytes.Length)"
    if($actual -cne $path){throw "Expected $path"}
    $client.Response.ContentLength64=$bytes.Length
    $client.Response.OutputStream.Write($bytes,0,$bytes.Length)
    $client.Response.Close()
}
function Confirm-Dialog($process,$title,$pattern,$button) {
    $until=[DateTime]::UtcNow.AddSeconds(100)
    $message=''
    do {
        Start-Sleep -Milliseconds 350
        if($process.HasExited){throw "Early exit $title $($process.ExitCode)"}
        $wnd=[LabDialog]::FindDialog($process.Id,$title)
        if($wnd -eq [IntPtr]::Zero){continue}
        if(!$button){[LabDialog]::Close($wnd,$process.Id);return}
        $items=[LabDialog]::Children($wnd,$process.Id)
        $message=$items.Text -join ' '
        $buttons=@($items | Where-Object {$_.IsButton -and $_.Text.Replace('&','') -eq $button})
        if($message -match $pattern -and $buttons.Count -eq 1) {
            [LabDialog]::Click($wnd,$buttons[0].Handle,$process.Id)
            Write-Lab "DIALOG $pattern accepted"
            return
        }
    } while([DateTime]::UtcNow -lt $until)
    throw "Dialog timeout $title $pattern $message"
}
function Finish-Helper($process,$expected) {
    $null=$process.Handle
    Confirm-Dialog $process Winluma "Winluma $expected" OK
    if(!$process.WaitForExit(15000) -or $process.ExitCode -ne 0){throw 'Updater failed'}
    Assert-Version $expected
}
New-Item -ItemType Directory $lab | Out-Null
Add-Type -Path "$media\LabDialog.cs"
Install-Lab "$media\Winluma-Setup.exe" ''
if((Get-Item $app).VersionInfo.ProductVersion -ne '1.1.0'){throw 'Published baseline mismatch'}
Test-OfflineLaunch $app
New-Item -Path $pref -Force | Out-Null
Set-ItemProperty $pref Language en
Set-ItemProperty $pref Theme light
# Load each release in its own process so the assemblies do not lock the installation.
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
Test-ProfileTransfer create
New-ItemProperty $pref -Name CheckDays -PropertyType QWord -Value 0 -Force | Out-Null
$sentinel=Join-Path $env:LOCALAPPDATA 'WindowsSetupManager\migration-check.txt'
New-Item -ItemType Directory -Path (Split-Path $sentinel) -Force | Out-Null
[IO.File]::WriteAllText($sentinel,'keep')
Write-Lab 'BUILD preparing offline sources'
if($os.ProductType -eq 1){
    Install-Lab "$media\inno.exe" "/DIR=$lab\Inno /NOICONS"
    $env:Path="$lab\Inno;$env:Path"
}
Expand-Archive "$media\source.zip" "$lab\src"
Expand-Archive "$media\portable.zip" "$lab\legacy"
Set-Location "$lab\src"
New-Item -ItemType Directory build | Out-Null
Copy-Item "$lab\legacy\extractor" build -Recurse
if($os.ProductType -eq 1){Copy-Item "$media\update-sign.ps1" packaging\authenticode.ps1 -Force}
$labSigner=New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Winluma CI Publisher' -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable
$cmsCert=New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Winluma CI Manifest' -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable
$tls=New-SelfSignedCertificate -DnsName localhost -CertStoreLocation Cert:\LocalMachine\My -KeyExportPolicy NonExportable
foreach($cert in @($labSigner,$tls)){
    Export-Certificate -Cert $cert -FilePath "$lab\$($cert.Thumbprint).cer" | Out-Null
    Import-Certificate -FilePath "$lab\$($cert.Thumbprint).cer" -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
}
$pins=@{PublisherPin=(Get-LabPin $labSigner);ManifestPin=(Get-LabPin $cmsCert)}
# Substitute only the two service origins in the disposable checkout.
foreach($file in @('core\ReleaseEngine.cs','updater\UpdateHost.cs')) {
    $path=(Resolve-Path $file).Path
    [IO.File]::WriteAllText($path,[IO.File]::ReadAllText($path).Replace('api.github.com','localhost').Replace('github.com','localhost'))
}
$versionTemplates=@{}
foreach($v in @('1.2.0','1.2.1')){
    foreach($file in @('core\ReleaseEngine.cs','core\AssemblyInfo.cs','packaging\setup.iss','packaging\app.manifest','packaging\driver-host.manifest')){
        $path=(Resolve-Path $file).Path
        if(!$versionTemplates.ContainsKey($path)){$versionTemplates[$path]=[IO.File]::ReadAllText($path)}
        [IO.File]::WriteAllText($path,$versionTemplates[$path].Replace('1.2.1',$v))
    }
    Write-Lab "BUILD signing $v"
    & .\build.ps1 -Package -Sign @pins -TimestampUrl '' 2>&1 | ForEach-Object {
        if("$_" -match 'error |Verified|failed'){Write-Lab "BUILD $_"}
    }
    Copy-Item dist "$lab\$v" -Recurse
}
Expand-Archive "$lab\1.2.0\Winluma-Portable-x64.zip" "$lab\portable"
Test-OfflineLaunch "$lab\portable\WindowsSetupManager.exe"
foreach($attempt in 1,2){
    Install-Lab "$lab\1.2.0\Winluma-Setup-x64.exe" '/TASKS=desktopicon'
    $menu=[Environment]::GetFolderPath('CommonPrograms')
    $desktopDir=[Environment]::GetFolderPath('CommonDesktopDirectory')
    $entries=@(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object DisplayName -match '^Win(quora|luma)')
    if($entries.Count -ne 1 -or $entries[0].DisplayName -notlike 'Winluma*' -or $entries[0].DisplayVersion -ne '1.2.0'){throw "Invalid migration registration $($entries.DisplayName)"}
    if((Test-Path "$menu\Windows Setup Manager\Winquora.lnk") -or !(Test-Path "$menu\Winluma\Winluma.lnk") -or !(Test-Path "$desktopDir\Winluma.lnk")){throw 'Migration shortcuts mismatch'}
    if((Get-Item $app).VersionInfo.ProductName -ne 'Winluma' -or (Get-ItemProperty $pref).Theme -ne 'light' -or (Get-ItemProperty $pref).CheckDays -ne 0 -or [IO.File]::ReadAllText($sentinel) -ne 'keep'){throw 'Migration identity or preference mismatch'}
    Test-ProfileTransfer read
    Write-Lab "Migration $attempt verified shortcuts, registration, settings and local file"
}
if((Get-FileHash $app).Hash -ne (Get-FileHash "$lab\portable\WindowsSetupManager.exe").Hash){throw 'Portable mismatch'}
Assert-Version '1.2.0'
Test-OfflineLaunch $app
netsh http add sslcert hostnameport=localhost:443 "certhash=$($tls.Thumbprint)" 'appid={672B13A7-8CEB-4DBC-A8E0-24C98436E8B4}' certstorename=MY
if($LASTEXITCODE){throw 'Loopback TLS binding failed'}
$server=New-Object Net.HttpListener
$server.Prefixes.Add('https://localhost:443/')
$server.Start()
New-ItemProperty $pref -Name CheckDays -Value 1 -PropertyType QWord -Force | Out-Null
$offline=Start-Process $app -PassThru
$failed=$server.GetContextAsync()
if(!$failed.Wait(90000)){throw 'No startup check'}
$failed.Result.Response.StatusCode=403
$failed.Result.Response.Close()
Start-Sleep -Seconds 3
if((Get-ItemProperty $pref).LastStable){throw 'Failed check suppressed the next retry'}
if(!$offline.CloseMainWindow() -or !$offline.WaitForExit(30000)){throw 'Failed to close after 403'}
Write-Lab 'HTTP 403 did not mark a successful check'
$desktop=Start-Process $app -PassThru
Send-Response '/repositories/1509151846/releases/latest' ([Text.Encoding]::UTF8.GetBytes('{"draft":false,"prerelease":false,"tag_name":"v1.2.1","body":"Isolated upgrade"}'))
Confirm-Dialog $desktop 'Winluma updates' '' ''
Confirm-Dialog $desktop Winluma 'install Winluma 1.2.1' OK
foreach($v in @('1.2.0','1.2.1')){
    foreach($asset in @('release-manifest.p7m','Winluma-Setup-x64.exe')){
        Send-Response "/nezq001/Winluma/releases/download/v$v/$asset" ([IO.File]::ReadAllBytes("$lab\$v\$asset"))
    }
}
$server.Stop()
if(!$desktop.HasExited -or !(Get-ItemProperty $pref).LastStable){throw 'Desktop did not complete automatic check'}
$updater=Get-Process -Name 'Wsm.Update-1.2.0'
Finish-Helper $updater '1.2.1'
Test-OfflineLaunch $app
$recovery=Start-Process "$install\Wsm.Update-1.2.1.exe" -ArgumentList restore -PassThru
Confirm-Dialog $recovery Winluma 'Restore previous version' Yes
Finish-Helper $recovery '1.2.0'
Test-ProfileTransfer restored
if(Test-Path "$install\Updates\transaction.txt"){throw 'Rollback transaction still active'}
Test-OfflineLaunch $app
Write-Lab 'WINLUMA-LAB PASS SIGNED-UPDATE-ROLLBACK'
