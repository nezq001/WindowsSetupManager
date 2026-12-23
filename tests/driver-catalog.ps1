# Verify an unmodified Microsoft Update Catalog sample without staging or binding a driver.
$ErrorActionPreference='Stop'
$tester=Join-Path (Split-Path $PSScriptRoot) 'build\DriverBrokerTests.exe'
$uri='https://catalog.s.download.windowsupdate.com/c/msdownload/update/driver/drvs/2018/04/e1565ca6-084e-45dc-ae81-48f70a057bec_ba1cd5081d383a595f627fc44c4704f9a87eba13.cab'
$temp=Join-Path ([IO.Path]::GetTempPath()) ('wsm-catalog-'+[guid]::NewGuid()+'.cab')
try {
    Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $temp -TimeoutSec 90
    if ((Get-FileHash $temp).Hash -ne 'C1BD6C4E65B1EFB4F1733D172C21EE1A2ED2E28086485C6B732333DE31FE15BD') {throw 'Unexpected reference package hash'}
    & $tester $temp
    if ($LASTEXITCODE -ne 0) {throw 'Reference package verification failed'}
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
}
