# Run only on disposable GitHub-hosted Windows runners.
param([switch]$PortableOnly)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw "Disposable hosted runner required" }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$install = Join-Path $env:ProgramFiles 'Windows Setup Manager'
$setup = Join-Path $root 'dist\WindowsSetupManager-Setup-x64.exe'
function Wait-Tool($file, $arguments) {
    $p = Start-Process -FilePath $file -ArgumentList $arguments -WindowStyle Hidden -PassThru
    if (!$p.WaitForExit(120000) -or $p.ExitCode -ne 0) { throw ("Installation test failed: " + $file) }
}
if (!$PortableOnly) {
    Wait-Tool $setup @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/DIR="' + $install + '"'))
    $exe = Join-Path $install 'WindowsSetupManager.exe'
    if ((Get-FileHash $exe).Hash -ne (Get-FileHash (Join-Path $root 'build\WindowsSetupManager.exe')).Hash) {throw 'Installed executable hash mismatch'}
    $broker = Join-Path $install 'Wsm.DriverHost.exe'
    if ((Get-FileHash $broker).Hash -ne (Get-FileHash (Join-Path $root 'build\Wsm.DriverHost.exe')).Hash) {throw 'Installed broker hash mismatch'}
    foreach($file in Get-ChildItem (Join-Path $root "build\extractor") -File){
        if((Get-FileHash (Join-Path $install ("extractor\"+$file.Name))).Hash -ne (Get-FileHash $file.FullName).Hash){throw "Installed extractor file mismatch"}
    }
    $invalid = Start-Process -FilePath $broker -ArgumentList @('install','invalid') -WindowStyle Hidden -Wait -PassThru
    if ($invalid.ExitCode -ne 87) {throw 'Broker accepted invalid selection'}
    $invalidVendor = Start-Process -FilePath $broker -ArgumentList @("stage-vendor","invalid") -WindowStyle Hidden -Wait -PassThru
    if ($invalidVendor.ExitCode -ne 87) {throw "Broker accepted invalid vendor ticket"}
    $invalidBatch = Start-Process -FilePath $broker -ArgumentList @("batch-backup","invalid") -WindowStyle Hidden -Wait -PassThru
    if ($invalidBatch.ExitCode -ne 87) {throw "Broker accepted invalid backup batch ticket"}
    $invalidMixed = Start-Process -FilePath $broker -ArgumentList @("batch-update","invalid") -WindowStyle Hidden -Wait -PassThru
    if ($invalidMixed.ExitCode -ne 87) {throw "Broker accepted invalid mixed driver update ticket"}
    if ((Get-Item $exe).VersionInfo.ProductVersion -cne (Get-Item $broker).VersionInfo.ProductVersion) {throw 'UI and broker release versions differ'}
    $p = Start-Process -FilePath $exe -PassThru -WindowStyle Hidden
    try {
        if (!$p.WaitForInputIdle(30000) -or $p.HasExited) {throw 'Installed UI startup failed'}
    } finally { if (!$p.HasExited) { $p.Kill(); $p.WaitForExit() } }
    Wait-Tool (Join-Path $install 'unins000.exe') @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
    if (Test-Path $exe) {throw 'Uninstall left the application executable behind'}
    Write-Output 'Installed hash, desktop startup and uninstallation passed'
}

$portable = Join-Path $env:RUNNER_TEMP ('winquora-portable-' + [Guid]::NewGuid().ToString('N'))
Expand-Archive -LiteralPath (Join-Path $root 'dist\WindowsSetupManager-Portable-x64.zip') -DestinationPath $portable
$portableExe = Join-Path $portable 'WindowsSetupManager.exe'
if ((Get-FileHash $portableExe).Hash -ne (Get-FileHash (Join-Path $root 'build\WindowsSetupManager.exe')).Hash) {throw 'Portable executable hash mismatch'}
foreach($file in Get-ChildItem (Join-Path $root 'build\extractor') -File){
    if((Get-FileHash (Join-Path $portable ('extractor\'+$file.Name))).Hash -ne (Get-FileHash $file.FullName).Hash){throw 'Portable extractor file mismatch'}
}
if(Test-Path (Join-Path $portable 'Wsm.DriverHost.exe')){throw 'Portable unexpectedly contains privileged broker'}
$p = Start-Process -FilePath $portableExe -PassThru -WindowStyle Hidden
try {
    if (!$p.WaitForInputIdle(30000) -or $p.HasExited) {throw 'Portable UI startup failed'}
} finally { if (!$p.HasExited) { $p.Kill(); $p.WaitForExit() } }
Write-Output 'Portable hashes, extractor, no privileged broker and desktop startup passed'
