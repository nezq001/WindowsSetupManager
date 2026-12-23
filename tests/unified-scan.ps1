# Read-only one-click scanner smoke. This queries Windows Update and official vendor metadata,
# but never downloads a driver package, stages a package, or changes device bindings.
param([string]$ApplicationPath = (Join-Path (Split-Path $PSScriptRoot) 'build\WindowsSetupManager.exe'))
$ErrorActionPreference='Stop'
$assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $ApplicationPath))
$scan=$assembly.GetType('Wsm.UnifiedDriverScan').GetMethod('Scan',[Reflection.BindingFlags]'Static,NonPublic')
$clock=[Diagnostics.Stopwatch]::StartNew()
$result=$scan.Invoke($null,@($true))
if($null -eq $result -or $null -eq $result.Offers -or $null -eq $result.Local){throw 'Scanner returned incomplete data'}
if($result.DeviceCount -eq 0 -and $result.Errors.Length -eq 0){throw 'Missing device inventory without a source error'}
Write-Output ("Devices: "+$result.DeviceCount+"; Local alternatives: "+$result.Local.Length+"; Vendor routes: "+$result.Vendors.Length+"; Elapsed: "+$clock.Elapsed.TotalSeconds+" s")
$result.Offers | Group-Object Status | ForEach-Object {Write-Output ($_.Name+": "+$_.Count)}
foreach($errorText in $result.Errors){Write-Output ("Source error: "+$errorText)}
if($result.Offers | Where-Object {$_.Status -eq 'missing' -and $_.WuaKey}){throw 'Missing device marked for unsupported rollback queue'}
$eligible=@($result.Offers | Where-Object {$_.BatchEligible -and $_.Status -in @('wua','vendor')})
foreach($offer in $eligible){if($offer.OriginalKey -notmatch '^[0-9a-f]{64}$'){throw 'External selection has no verified original fingerprint'}}
Write-Output ('External offers eligible for preparation: '+$eligible.Count)
Write-Output 'PASS unified read-only search; no driver operations invoked.'
