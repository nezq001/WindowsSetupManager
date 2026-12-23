# Read-only validation. The operator supplies official ZIPs already acquired
# under vendor download terms. No system driver is staged or installed.
param(
    [Parameter(Mandatory=$true)][string]$WiredZip,
    [Parameter(Mandatory=$true)][string]$WifiZip,
    [string]$RealtekCab,
    [string]$AssemblyPath=(Join-Path (Split-Path $PSScriptRoot) 'build\WindowsSetupManager.exe')
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$build=(Resolve-Path (Join-Path $root 'build')).Path
$assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$scan=$assembly.GetType('Wsm.VendorPackage').GetMethod('FindCandidates',$flags)
$extract=$assembly.GetType('Wsm.VendorDrivers').GetMethod('ExtractZip',$flags)
$nested=$assembly.GetType('Wsm.VendorPackage').GetMethod('InspectNestedArchive',$flags)
$extractCab=$assembly.GetType('Wsm.Cabinet').GetMethod('Extract',$flags)
$work=Join-Path $build ('vendor-intel-fixture-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    foreach($sample in @(
        @{Name='wired';Path=$WiredZip;HardwareId='PCI\VEN_8086&DEV_15F3&REV_01'},
        @{Name='wifi';Path=$WifiZip;HardwareId='PCI\VEN_8086&DEV_272B&SUBSYS_00F08086'}
    )){
        $dest=Join-Path $work $sample.Name
        New-Item -ItemType Directory -Path $dest | Out-Null
        $extract.Invoke($null,[object[]]@([string](Resolve-Path -LiteralPath $sample.Path).Path,[string]$dest))
        $device=[Wsm.VendorDevice]::new()
        $device.Vendor='Intel';$device.Class='Net'
        # Test identities from the driver model sections, not this machine.
        $device.HardwareIds=[string[]]@($sample.HardwareId)
        $found=@($scan.Invoke($null,[object[]]@($device.PSObject.BaseObject,[string]$dest)))
        if($found.Count -lt 1){throw "No matching signed INF for $($sample.Name) fixture"}
        Write-Output ("PASS Intel "+$sample.Name+": "+$found.Count+" catalog-signed exact hardware matches")
        foreach($inf in $found){Write-Output ($inf.RelativePath+" | "+$inf.Provider+" | "+$inf.Version)}
        if($sample.Name -eq 'wifi'){
            $nestedRoot=Join-Path $work 'nested-fixture'
            New-Item -ItemType Directory -Path $nestedRoot|Out-Null
            Copy-Item -LiteralPath (Resolve-Path -LiteralPath $sample.Path).Path -Destination (Join-Path $nestedRoot 'inner.zip')
            $nestedMatches=@($nested.Invoke($null,[object[]]@($device.PSObject.BaseObject,[string]$nestedRoot)))
            if($nestedMatches.Count -lt 1){throw 'Nested ZIP was not inspected'}
            Write-Output "PASS nested Intel ZIP: $($nestedMatches.Count) catalog-signed exact hardware matches"
        }
        $device.HardwareIds=[string[]]@('PCI\VEN_8086&DEV_FFFF')
        if(@($scan.Invoke($null,[object[]]@($device.PSObject.BaseObject,[string]$dest))).Count -ne 0){throw 'Unexpected unrelated hardware match'}
        Write-Output 'PASS unrelated Intel fixture ID refused'
    }
    if($RealtekCab){
        $cab=(Resolve-Path -LiteralPath $RealtekCab).Path
        if((Get-FileHash $cab -Algorithm SHA256).Hash -ne 'A222F1AD7C9E7F97E768249967C378781B93B968E840D4B9AE426244FEC2CC52'){
            throw 'Realtek reference package hash mismatch'
        }
        $dest=Join-Path $work 'realtek'
        New-Item -ItemType Directory -Path $dest | Out-Null
        $extractCab.Invoke($null,[object[]]@([string]$cab,[string]$dest))
        $device=[Wsm.VendorDevice]::new()
        $device.Vendor='Realtek';$device.Class='Net'
        $device.HardwareIds=[string[]]@('PCI\VEN_10EC&DEV_8125&SUBSYS_0A6E1028&REV_05')
        $found=@($scan.Invoke($null,[object[]]@($device.PSObject.BaseObject,[string]$dest)))
        if($found.Count -lt 1){throw 'No matching signed Realtek INF for CAB fixture'}
        foreach($inf in $found){Write-Output ($inf.RelativePath+" | "+$inf.Provider+" | "+$inf.Version)}
        $device.HardwareIds=[string[]]@('PCI\VEN_10EC&DEV_FFFF')
        if(@($scan.Invoke($null,[object[]]@($device.PSObject.BaseObject,[string]$dest))).Count -ne 0){throw 'Unexpected unrelated Realtek hardware match'}
        Write-Output 'PASS Realtek official Catalog CAB fixture and unrelated ID refused'
    }
} finally {
    $resolved=(Resolve-Path -LiteralPath $work).Path
    if(!$resolved.StartsWith($build+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Unsafe cleanup path'}
    [IO.Directory]::Delete($resolved,$true)
}
