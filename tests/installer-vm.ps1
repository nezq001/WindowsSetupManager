# Run only on disposable GitHub-hosted Windows runners.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw "Disposable hosted runner required" }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$install = Join-Path $env:ProgramFiles 'Windows Setup Manager'
$setup = Join-Path $root 'dist\WindowsSetupManager-Setup-x64.exe'
function Wait-Tool($file, $arguments) {
    $p = Start-Process -FilePath $file -ArgumentList $arguments -WindowStyle Hidden -PassThru
    if (!$p.WaitForExit(120000) -or $p.ExitCode -ne 0) { throw ("Installation test failed: " + $file) }
}
Wait-Tool $setup @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/DIR="' + $install + '"'))
$exe = Join-Path $install 'WindowsSetupManager.exe'
if ((Get-FileHash $exe).Hash -ne (Get-FileHash (Join-Path $root 'build\WindowsSetupManager.exe')).Hash) {throw 'Installed executable hash mismatch'}
$broker = Join-Path $install 'Wsm.DriverHost.exe'
if ((Get-FileHash $broker).Hash -ne (Get-FileHash (Join-Path $root 'build\Wsm.DriverHost.exe')).Hash) {throw 'Installed broker hash mismatch'}
$invalid = Start-Process -FilePath $broker -ArgumentList @('install','invalid') -WindowStyle Hidden -Wait -PassThru
if ($invalid.ExitCode -ne 87) {throw 'Broker accepted invalid selection'}
$p = Start-Process -FilePath $exe -PassThru -WindowStyle Hidden
try {
    if (!$p.WaitForInputIdle(30000) -or $p.HasExited) {throw 'Installed UI startup failed'}
} finally { if (!$p.HasExited) { $p.Kill(); $p.WaitForExit() } }
Wait-Tool (Join-Path $install 'unins000.exe') @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
if (Test-Path $exe) {throw 'Uninstall left the application executable behind'}
Write-Output 'Installed hash, desktop startup and uninstallation passed'
