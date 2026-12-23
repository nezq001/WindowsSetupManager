# Read-only driver backup lab on the current Windows machine.
# Copies originals to an isolated build folder, verifies contents and catalog,
# then removes only that fixture. No broker/UAC, stage, install or rollback calls.
param([string]$BrokerPath=(Join-Path (Split-Path $PSScriptRoot) 'build\Wsm.DriverHost.exe'))
$ErrorActionPreference='Stop'
if($PSVersionTable.PSEdition -eq 'Core'){
    & (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe') -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -BrokerPath $BrokerPath
    if($LASTEXITCODE -ne 0){throw 'Windows PowerShell backup fixture failed'}
    return
}
$broker=(Resolve-Path -LiteralPath $BrokerPath).Path
$assembly=[Reflection.Assembly]::LoadFrom($broker)
$backup=$assembly.GetType('Wsm.DriverBackup')
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$native=$assembly.GetType('Wsm.DriverNative')
$signature=$assembly.GetType('Wsm.VendorSignature').GetMethod('InfMatches',$flags)
$classes=$assembly.GetType('Wsm.DriverTicket').GetMethod('ClassName',[Reflection.BindingFlags]'Static,Public')
$store=$backup.GetMethod('StoredInf',$flags)
$snapshot=$backup.GetMethod('SnapshotPackage',$flags)
$verify=$backup.GetMethod('VerifySnapshot',$flags)
$build=(Resolve-Path -LiteralPath (Join-Path (Split-Path $PSScriptRoot) 'build')).Path
$work=Join-Path $build ('driver-backup-readonly-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try{
    $backup.GetMethod('TrustedParent',$flags).Invoke($null,[object[]]@([string]$env:ProgramData))
    Write-Output 'PASS ProgramData ancestor permissions (read-only)'
    $candidates=@($native.GetMethod('List').Invoke($null,@()))
    # Exercise an inbox original in addition to installed OEM candidates.
    $inbox=Join-Path $env:WINDIR 'INF\monitor.inf'
    if(Test-Path -LiteralPath $inbox){
        $monitor=[Wsm.DriverCandidate]::new()
        $monitor.Instance='MONITOR\WSM_PROBE'
        $monitor.Name='Windows inbox monitor fixture'
        $monitor.ClassGuid='4d36e96e-e325-11ce-bfc1-08002be10318'
        $monitor.CurrentInf='monitor.inf'
        $monitor.CurrentHash=(Get-FileHash -LiteralPath $inbox -Algorithm SHA256).Hash
        $monitor.Inf='oem1.inf'
        $monitor.Hash='1'*64
        $candidates+=@($monitor)
    }
    if($candidates.Count -eq 0){throw 'No accessible driver package for backup lab'}
    foreach($device in $candidates){
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $candidate=$device.PSObject.BaseObject
        $source=$store.Invoke($null,[object[]]@($candidate))
        $item=Join-Path $work ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $item|Out-Null
        $manifest=$snapshot.Invoke($null,[object[]]@([string]$source,[string]$item,$candidate,$false,[long]-1))
        $inf=$verify.Invoke($null,[object[]]@([string]$item,$candidate,[string]$manifest,$false))
        $class=$classes.Invoke($null,[object[]]@([string]$candidate.ClassGuid))
        $signed=$signature.Invoke($null,[object[]]@([string]$inf,[string]$class))
        if($candidate.CurrentInf -match '^oem\d+\.inf$' -and !$signed){throw 'Copied original OEM INF signature invalid'}
        $bytes=(Get-ChildItem -LiteralPath (Join-Path $item 'payload') -File -Recurse | Measure-Object Length -Sum).Sum
        Write-Output ('PASS {0} | {1} | {2} bytes | copied certificate: {3} | {4:F1} s' -f $candidate.Name,$candidate.CurrentInf,$bytes,$signed,$watch.Elapsed.TotalSeconds)
    }
}finally{
    $resolved=(Resolve-Path -LiteralPath $work).Path
    if(![string]::Equals([IO.Path]::GetDirectoryName($resolved),$build,[StringComparison]::OrdinalIgnoreCase) -or
        ![IO.Path]::GetFileName($resolved).StartsWith('driver-backup-readonly-',[StringComparison]::Ordinal) -or
        ((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unsafe backup lab cleanup path'}
    [IO.Directory]::Delete($resolved,$true)
}
