# Verify an unmodified Microsoft Update Catalog sample. Only an elevated disposable
# GitHub-hosted Windows runner can stage the verified INF with no matching device.
# On developer systems this fixture only reads, extracts and verifies driver files.
$ErrorActionPreference='Stop'
$tester=Join-Path (Split-Path $PSScriptRoot) 'build\DriverBrokerTests.exe'
$uri='https://catalog.s.download.windowsupdate.com/c/msdownload/update/driver/drvs/2018/04/e1565ca6-084e-45dc-ae81-48f70a057bec_ba1cd5081d383a595f627fc44c4704f9a87eba13.cab'
$sampleFolder = Join-Path ([IO.Path]::GetTempPath()) ("wsm-catalog-extract-"+[guid]::NewGuid())
$temp=Join-Path ([IO.Path]::GetTempPath()) ('wsm-catalog-'+[guid]::NewGuid()+'.cab')
try {
    Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $temp -TimeoutSec 90
    if ((Get-FileHash $temp).Hash -ne 'C1BD6C4E65B1EFB4F1733D172C21EE1A2ED2E28086485C6B732333DE31FE15BD') {throw 'Unexpected reference package hash'}
    & $tester $temp
    if ($LASTEXITCODE -ne 0) {throw 'Reference package verification failed'}
    New-Item -ItemType Directory -Path $sampleFolder | Out-Null
    & "$env:WINDIR\System32\expand.exe" -F:* $temp $sampleFolder | Out-Null
    if($LASTEXITCODE -ne 0){throw 'Fixture extraction failed'}
    $zip=Join-Path $sampleFolder "fixture.zip"
    Compress-Archive -Path "$sampleFolder\*.inf","$sampleFolder\*.cat","$sampleFolder\*.icm" -DestinationPath $zip
    $null=[Reflection.Assembly]::LoadFrom((Join-Path (Split-Path $PSScriptRoot) "build\WindowsSetupManager.exe"))
    $device=[Wsm.VendorDevice]::new()
    $device.Class="Monitor";$device.HardwareIds=@("MONITOR\DELD0DA")
    $result=[Wsm.VendorDrivers]::Inspect($device,$zip,$true)
    if($result -notmatch "P2419H.inf"){throw 'Expected signed model absent'}
    $device.HardwareIds=@("MONITOR\WSM_FAKE")
    $refused=$false
    try { [Wsm.VendorDrivers]::Inspect($device,$zip,$true) | Out-Null } catch {if($_.Exception.GetBaseException() -is [IO.InvalidDataException]) {$refused=$true} else {throw}}
    if(!$refused){throw 'Nonmatching model accepted'}
    Write-Output "PASS signed vendor ZIP inspection: exact hardware match; unrelated hardware refused."
} finally {
    if(Test-Path -LiteralPath $sampleFolder){[IO.Directory]::Delete($sampleFolder,$true)}
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
}
