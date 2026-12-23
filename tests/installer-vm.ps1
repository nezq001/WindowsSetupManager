# Run only on disposable GitHub-hosted Windows runners.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw "Disposable hosted runner required" }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$install = Join-Path $env:RUNNER_TEMP ('wsm-install-' + [guid]::NewGuid())
$setup = Join-Path $root 'dist\WindowsSetupManager-Setup-x64.exe'
function Wait-Tool($file, $arguments) {
    $p = Start-Process -FilePath $file -ArgumentList $arguments -WindowStyle Hidden -PassThru
    if (!$p.WaitForExit(120000) -or $p.ExitCode -ne 0) { throw ("Installation test failed: " + $file) }
}
Wait-Tool $setup @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/DIR="' + $install + '"'))
$exe = Join-Path $install 'WindowsSetupManager.exe'
if ((Get-FileHash $exe).Hash -ne (Get-FileHash (Join-Path $root 'build\WindowsSetupManager.exe')).Hash) {throw 'Installed executable hash mismatch'}
$p = Start-Process -FilePath $exe -PassThru -WindowStyle Hidden
try {
    if (!$p.WaitForInputIdle(30000) -or $p.HasExited) {throw 'Installed UI startup failed'}
} finally { if (!$p.HasExited) { $p.Kill(); $p.WaitForExit() } }
Wait-Tool (Join-Path $install 'unins000.exe') @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART')
if (Test-Path $exe) {throw 'Uninstall left the application executable behind'}
Write-Output 'Installed hash, desktop startup and uninstallation passed'
