$ErrorActionPreference='Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true') {throw 'Disposable hosted CI only.'}
$lab=Join-Path $env:RUNNER_TEMP 'WinquoraSignedLab'
New-Item -ItemType Directory -Path $lab | Out-Null
$publisher=New-SelfSignedCertificate -Subject 'CN=Winquora CI Publisher' -Type CodeSigningCert -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable
$manifest=New-SelfSignedCertificate -Subject 'CN=Winquora CI Manifest' -Type CodeSigningCert -CertStoreLocation Cert:\CurrentUser\My -KeyExportPolicy NonExportable
$public=Export-Certificate -Cert $publisher -FilePath "$lab\publisher.cer"
Import-Certificate -FilePath $public.FullName -CertStoreLocation Cert:\LocalMachine\Root | Out-Null
$sha=[Security.Cryptography.SHA256]::Create()
function Get-LabPin($cert) { [BitConverter]::ToString($sha.ComputeHash($cert.RawData)).Replace('-','') }
$parameters=@{Package=$true;Sign=$true;PublisherPin=(Get-LabPin $publisher);ManifestPin=(Get-LabPin $manifest);TimestampUrl=''}
$versions=@('1.1.0','1.1.1')
foreach ($version in $versions) {
    foreach ($path in @('core/AssemblyInfo.cs','core/ReleaseEngine.cs','packaging/setup.iss')) {
        $file=(Resolve-Path $path).Path
        [IO.File]::WriteAllText($file,[IO.File]::ReadAllText($file).Replace('1.1.0',$version))
    }
    & ./build.ps1 @parameters
    Copy-Item dist "$lab\$version" -Recurse
}
$installer="$lab\1.1.0\WindowsSetupManager-Setup-x64.exe"
$p=Start-Process -FilePath $installer -ArgumentList '/VERYSILENT /NORESTART /SUPPRESSMSGBOXES /SP-' -Wait -PassThru
if ($p.ExitCode) {throw "Baseline installation failed $($p.ExitCode)"}
$install=Join-Path $env:ProgramFiles 'Windows Setup Manager'
$assembly=[Reflection.Assembly]::LoadFrom("$install\Wsm.Update-1.1.0.exe")
$hostType=$assembly.GetType('Wsm.UpdateHost',$true)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$apply=$hostType.GetMethod('Apply',$flags)
$restore=$hostType.GetMethod('Restore',$flags)
$fetch=[Func[string,string,long,byte[]]]{param($version,$name,$limit) return ,([IO.File]::ReadAllBytes("$lab\$version\$name"))}
function Assert-LabReject([scriptblock]$Operation) {
    try { & $Operation } catch { Write-Output "Rejected: $($_.Exception.GetBaseException().Message)"; return }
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
Assert-LabVersion '1.1.0'
foreach ($name in @('release-manifest.p7m','WindowsSetupManager-Setup-x64.exe')) {
    $path="$lab\1.1.1\$name"
    $original=[IO.File]::ReadAllBytes($path)
    $changed=$original.Clone()
    $changed[$changed.Length-1]=$changed[$changed.Length-1] -bxor 1
    [IO.File]::WriteAllBytes($path,$changed)
    Assert-LabReject { $apply.Invoke($null,[object[]]@('1.1.0','1.1.1',$fetch)) }
    [IO.File]::WriteAllBytes($path,$original)
    Assert-LabVersion '1.1.0'
}
$apply.Invoke($null,[object[]]@('1.1.0','1.1.1',$fetch))
Assert-LabVersion '1.1.1'
Assert-LabReject { $apply.Invoke($null,[object[]]@('1.1.1','1.1.0',$fetch)) }
$restore.Invoke($null,@())
Assert-LabVersion '1.1.0'
Assert-LabReject { $restore.Invoke($null,@()) }
Write-Output 'PASS isolated signed update and local rollback.'
