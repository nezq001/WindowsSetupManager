$ErrorActionPreference='Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true') {throw 'Disposable hosted CI only.'}
$lab=Join-Path $env:RUNNER_TEMP 'WinlumaSignedLab'
New-Item -ItemType Directory -Path $lab | Out-Null
$publisher=New-SelfSignedCertificate -Subject 'CN=Winluma CI Publisher' -Type CodeSigningCert -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable
$manifest=New-SelfSignedCertificate -Subject 'CN=Winluma CI Manifest' -Type CodeSigningCert -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable
$public=Export-Certificate -Cert $publisher -FilePath "$lab\publisher.cer"
Import-Certificate -FilePath $public.FullName -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
$sha=[Security.Cryptography.SHA256]::Create()
function Get-LabPin($cert) { [BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-','') }
$parameters=@{Package=$true;Sign=$true;PublisherPin=(Get-LabPin $publisher);ManifestPin=(Get-LabPin $manifest);TimestampUrl=''}
$versions=@('1.2.0','1.2.1')
$versionTemplates=@{}
foreach ($version in $versions) {
    foreach ($path in @('core/AssemblyInfo.cs','core/ReleaseEngine.cs','packaging/setup.iss','packaging/app.manifest','packaging/driver-host.manifest')) {
        $file=(Resolve-Path $path).Path
        if(!$versionTemplates.ContainsKey($file)){$versionTemplates[$file]=[IO.File]::ReadAllText($file)}
        [IO.File]::WriteAllText($file,$versionTemplates[$file].Replace('1.2.1',$version))
    }
    & ./build.ps1 @parameters
    Copy-Item dist "$lab\$version" -Recurse
}
$installer="$lab\1.2.0\Winluma-Setup-x64.exe"
$p=Start-Process -FilePath $installer -ArgumentList '/VERYSILENT /NORESTART /SUPPRESSMSGBOXES /SP-' -Wait -PassThru
if ($p.ExitCode) {throw "Baseline installation failed $($p.ExitCode)"}
$install=Join-Path $env:ProgramFiles 'Windows Setup Manager'
$assembly=[Reflection.Assembly]::LoadFrom("$install\Wsm.Update-1.2.0.exe")
$hostType=$assembly.GetType('Wsm.UpdateHost',$true)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
$download=$hostType.GetMethod('Download',$flags)
$sums=$download.Invoke($null,[object[]]@('1.0.0','SHA256SUMS.txt',[long]65536))
if([Text.Encoding]::ASCII.GetString($sums) -notmatch 'WindowsSetupManager-Setup-x64.exe'){throw 'Unexpected GitHub asset'}
$engine=$assembly.GetType('Wsm.ReleaseEngine',$true)
$check=$engine.GetMethod('Check',$flags)
foreach($beta in @($false,$true)){
    $message=$check.Invoke($null,[object[]]@($true,$beta,$null))
    if($message -notmatch 'latest version|No newer release|Available stable release|Winluma '){throw $message}
    Write-Output "PASS GitHub release discovery beta=$beta"
}
$apply=$hostType.GetMethod('Apply',$flags)
$restore=$hostType.GetMethod('Restore',$flags)
$fetch=[Func[string,string,long,byte[]]]{param($version,$name,$limit) return ,([IO.File]::ReadAllBytes("$lab\$version\$name"))}
function Assert-LabReject([scriptblock]$Operation,[string]$Pattern) {
    try { & $Operation } catch {
        $reason=$_.Exception.GetBaseException().Message
        if($reason -notmatch $Pattern){throw}
        Write-Output "Rejected: $reason"; return
    }
    throw 'Invalid update accepted.'
}
function Assert-LabVersion([string]$Expected) {
    foreach($file in @('WindowsSetupManager.exe','Wsm.DriverHost.exe',"Wsm.Update-$Expected.exe")){
        $path=Join-Path $install $file
        if ((Get-Item $path).VersionInfo.ProductVersion -cne $Expected -or
            (Get-AuthenticodeSignature $path).Status -ne 'Valid') {throw "Installed identity mismatch $file $Expected"}
    }
    Write-Output "PASS verified installed version $Expected"
}
Assert-LabVersion '1.2.0'
Assert-LabReject { & ./packaging/draft-signed.ps1 -PublisherPin $parameters.PublisherPin -ManifestPin $parameters.ManifestPin } 'timestamped production publisher'
# Use the trusted publisher to sign a valid CMS with the wrong role.
$cmsPath="$lab\1.2.1\release-manifest.p7m"
$goodCms=[IO.File]::ReadAllBytes($cmsPath)
$otherCms=& {
    . ./packaging/sign-release.ps1
    $cms=New-Object Security.Cryptography.Pkcs.SignedCms
    $cms.Decode($goodCms)
    New-ReleaseCms $cms.ContentInfo.Content $publisher
}
[IO.File]::WriteAllBytes($cmsPath,$otherCms)
Assert-LabReject { $apply.Invoke($null,[object[]]@('1.2.0','1.2.1',$fetch)) } 'Unexpected release signer'
[IO.File]::WriteAllBytes($cmsPath,$goodCms)
$foreign=(Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName -Descending | Select-Object -First 1).FullName
$foreignVersion=(Get-Item $foreign).VersionInfo.ProductVersion.Trim()
Assert-LabReject { $hostType.GetMethod('Publisher',$flags).Invoke($null,[object[]]@($foreign,$foreignVersion)) } 'Unexpected publisher'
$key='HKCU:\Software\WindowsSetupManager\UI'
New-Item -Path $key -Force | Out-Null
Set-ItemProperty $key -Name Language -Value 'en'
foreach ($name in @('release-manifest.p7m','Winluma-Setup-x64.exe')) {
    $path="$lab\1.2.1\$name"
    $original=[IO.File]::ReadAllBytes($path)
    $changed=$original.Clone()
    $changed[$changed.Length-1]=$changed[$changed.Length-1] -bxor 1
    [IO.File]::WriteAllBytes($path,$changed)
    $pattern=if($name -like '*.exe'){'Invalid installer bytes'}else{'Invalid manifest signature'}
    Assert-LabReject { $apply.Invoke($null,[object[]]@('1.2.0','1.2.1',$fetch)) } $pattern
    [IO.File]::WriteAllBytes($path,$original)
    Assert-LabVersion '1.2.0'
}
$busy=[IO.File]::OpenRead("$install\WindowsSetupManager.exe")
try {
    Assert-LabReject { $apply.Invoke($null,[object[]]@('1.2.0','1.2.1',$fetch)) } 'Close all Winluma'
    if(Test-Path "$install\Updates\transaction.txt"){throw 'Locked files left a pending update'}
} finally {$busy.Dispose()}
# Simulate an unexpected helper at the target path. Inno must leave that
# versioned file alone, so the post-install check triggers automatic recovery.
$futureHelper="$install\Wsm.Update-1.2.1.exe"
Copy-Item "$install\Wsm.Update-1.2.0.exe" $futureHelper
Assert-LabReject { $apply.Invoke($null,[object[]]@('1.2.0','1.2.1',$fetch)) } 'Previous version restored.*Wsm.Update-1.2.1.exe'
Assert-LabVersion '1.2.0'
Remove-Item -LiteralPath $futureHelper
$apply.Invoke($null,[object[]]@('1.2.0','1.2.1',$fetch))
Assert-LabVersion '1.2.1'
$busy=[IO.File]::OpenRead("$install\Wsm.DriverHost.exe")
try {
    Assert-LabReject { $restore.Invoke($null,@()) } 'Close all Winluma'
    if((Get-Content "$install\Updates\transaction.txt")[0] -ne 'complete'){throw 'Rollback state lost'}
} finally {$busy.Dispose()}
Assert-LabReject { $apply.Invoke($null,[object[]]@('1.2.1','1.2.0',$fetch)) } 'Expected a newer version'
$backup="$install\Updates\1.2.0\Winluma-Setup-x64.exe"
[IO.File]::AppendAllText($backup,'changed')
Assert-LabReject { $restore.Invoke($null,@()) } 'integrity verification failed'
Assert-LabVersion '1.2.1'
Copy-Item $installer $backup -Force
$restore.Invoke($null,@())
Assert-LabVersion '1.2.0'
Assert-LabReject { $restore.Invoke($null,@()) } 'transaction.txt|cannot find'
if ((Get-ItemProperty $key).Language -ne 'en') {throw 'Lost settings'}
Write-Output 'PASS isolated signed update and local rollback.'
