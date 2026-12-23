# Validate the native test fixture itself on a disposable hosted Windows runner.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }
if ([string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)) { throw 'Hosted runner temp directory unavailable' }
. (Join-Path $PSScriptRoot 'cleanup-volume-fixture.ps1')
$id = [Guid]::NewGuid().ToString('N')
$folder = Join-Path $env:RUNNER_TEMP ('winquora-volume-probe-' + $id)
New-Item -ItemType Directory -Path $folder | Out-Null
$fixture = $null
try {
    $sid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User
    $fixture = New-CleanupFixtureVolume $folder $id $sid
    Write-Output 'PASS new image attached and its own fixed NTFS partition verified'
    Dismount-CleanupFixtureVolume $fixture
    Write-Output 'PASS exact fixture image detached'
    $newRoot = Mount-CleanupFixtureVolumeAtNewLetter $fixture
    if ($newRoot -eq $fixture.Root) { throw 'Fixture drive letter did not change' }
    Write-Output 'PASS same fixture volume remounted at a different drive letter'
} finally {
    if ($fixture) {
        Dismount-CleanupFixtureVolume $fixture
        Remove-Item -LiteralPath $fixture.ImagePath -Force
    }
    [IO.Directory]::Delete($folder)
}
