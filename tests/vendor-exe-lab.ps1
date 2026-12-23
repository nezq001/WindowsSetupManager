# Run only with vendor EXEs already obtained under their licenses.
# This test reads, extracts and verifies. It never stages or installs a driver.
param(
 [Parameter(Mandatory)][string]$NvidiaExe,
 [Parameter(Mandatory)][string]$AmdExe
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$assembly=[Reflection.Assembly]::LoadFrom((Join-Path $root 'build\WindowsSetupManager.exe'))
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$extract=$assembly.GetType('Wsm.VendorArchive').GetMethod('Extract',$flags)
$publisher=$assembly.GetType('Wsm.VendorSignature').GetMethod('Publisher',$flags)
$scan=$assembly.GetType('Wsm.VendorPackage').GetMethod('FindCandidates',$flags)
$work=Join-Path (Join-Path $root 'build') ('vendor-lab-'+[guid]::NewGuid().ToString('N'))
New-Item -Type Directory -Path $work|Out-Null
try {
 foreach($test in @(@{Vendor='NVIDIA';File=$NvidiaExe},@{Vendor='AMD';File=$AmdExe})){
    $path=(Resolve-Path -LiteralPath $test.File).Path
    $vendor=[string]$test.Vendor
    $null=$publisher.Invoke($null,[object[]]@([string]$path,$vendor))
    $destination=Join-Path $work $vendor
    New-Item -Type Directory -Path $destination|Out-Null
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $extract.Invoke($null,[object[]]@([string]$path,[string]$destination))
    $clock.Stop()
    if($vendor -eq 'NVIDIA'){
        $device=[Wsm.VendorDrivers]::Devices()|Where-Object {$_.Vendor -eq 'NVIDIA' -and $_.Class -eq 'Display'}|Select-Object -First 1
        if(!$device){Write-Output 'NVIDIA: archive verified; no NVIDIA display device for local match.';continue}
    }else{
        # Known model entry from the tested 26.12.1 package. This is a test fixture, not an installed AMD device.
        $device=[Wsm.VendorDevice]::new()
        $device.Vendor='AMD';$device.Class='Display'
        $device.HardwareIds=@('PCI\VEN_1002&DEV_747E&SUBSYS_64781025&REV_FF','PCI\VEN_1002&DEV_747E&SUBSYS_64781025')
    }
    $candidates=$scan.Invoke($null,[object[]]@($device.PSObject.BaseObject,[string]$destination))
    if($candidates.Count -lt 1){throw "No compatible signed INF in $vendor reference package"}
    $device.HardwareIds=@('PCI\VEN_0000&DEV_0000')
    if($scan.Invoke($null,[object[]]@($device.PSObject.BaseObject,[string]$destination)).Length -ne 0){throw 'Unrelated ID unexpectedly matched'}
    Write-Output ("PASS $vendor publisher, SFX extraction ("+$clock.Elapsed.TotalSeconds+" s), "+$candidates.Length+" compatible signed INF, unrelated ID refused.")
 }
}finally {
 $resolved=(Resolve-Path -LiteralPath $work).Path
 if(!$resolved.StartsWith((Resolve-Path -LiteralPath (Join-Path $root build)).Path+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe cleanup path'}
 [IO.Directory]::Delete($resolved,$true)
}
