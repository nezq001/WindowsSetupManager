# Read/extract an already downloaded official NVIDIA package and verify its selection.
# Reflection loads the assemblies for read-only helpers; it does not start the broker.
param([Parameter(Mandatory=$true)][string]$NvidiaExe)
$ErrorActionPreference='Stop'
if($PSVersionTable.PSEdition -eq 'Core'){
    & (Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe') -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath -NvidiaExe $NvidiaExe
    if($LASTEXITCODE -ne 0){throw 'Driver update lab failed'}
    return
}
$root=Split-Path $PSScriptRoot
$app=[Reflection.Assembly]::LoadFrom((Join-Path $root 'build\WindowsSetupManager.exe'))
$broker=[Reflection.Assembly]::LoadFrom((Join-Path $root 'build\Wsm.DriverHost.exe'))
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$native=$app.GetType('Wsm.DriverNative')
$vendor=$app.GetType('Wsm.VendorDrivers')
$package=$app.GetType('Wsm.VendorPackage')
$describe=$broker.GetType('Wsm.VendorStage').GetMethod('DescribeSelected',$flags)
$device=@($vendor.GetMethod('Devices').Invoke($null,@()) | Where-Object {$_.Vendor -eq 'NVIDIA' -and $_.Class -eq 'Display'}) | Select-Object -First 1
if(!$device){throw 'A supported NVIDIA display device is required for this read-only reference lab'}
$device=$device.PSObject.BaseObject
$original=$native.GetMethod('GetVerifiedOriginal',$flags).Invoke($null,@($device.Instance))
$beforeVersion=$original.CurrentVersion
$beforeHash=$original.CurrentHash
$inspection=$vendor.GetMethod('InspectDetailed').Invoke($null,[object[]]@($device,(Resolve-Path -LiteralPath $NvidiaExe).Path,$true))
$ticket=$null
try{
    $select=$package.GetMethod('SelectUpdate',$flags)
    try{
        $current=$select.Invoke($null,[object[]]@($inspection,$original))
        Write-Output ('Compatible newer candidate for actual device: '+$current.Version)
    }catch{
        if($_.Exception.GetBaseException() -isnot [InvalidOperationException]){throw}
        Write-Output ('Read-only actual selection declined: '+$_.Exception.GetBaseException().Message)
    }
    # Change only the in-memory fixture to exercise a lower version. This identity
    # would fail the real broker's current-original check and is never submitted.
    $original.CurrentVersion='0.0.0.0'
    $selected=$select.Invoke($null,[object[]]@($inspection,$original))
    if(!$selected){throw 'No signed candidate for older-version fixture'}
    $ticket=$package.GetMethod('Prepare',$flags).Invoke($null,[object[]]@($inspection,$selected))
    $preview=$describe.Invoke($null,[object[]]@($ticket,$device.Instance,$selected.Hash))
    if(!$preview.Contains($selected.Hash)){throw 'Broker did not identify selected INF digest'}
    $refused=$false
    try{$null=$describe.Invoke($null,[object[]]@($ticket,$device.Instance,('0'*64)))}catch{
        if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}
        $refused=$true
    }
    if(!$refused){throw 'Broker accepted changed selected INF digest'}
    $after=$native.GetMethod('GetVerifiedOriginal',$flags).Invoke($null,@($device.Instance))
    if($after.CurrentVersion -ne $beforeVersion -or $after.CurrentHash -ne $beforeHash){throw 'Active driver changed during reference lab'}
    Write-Output ('PASS real signed NVIDIA package, unique fixture INF '+$selected.Version+', digest-bound broker preview and unchanged active driver.')
}finally{
    if($ticket){$null=$package.GetMethod('RemoveRequest',$flags).Invoke($null,@($ticket))}
    $inspection.Dispose()
}
