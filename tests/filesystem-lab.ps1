# Real read-only CHKDSK smoke on an explicitly identified disposable hosted runner volume.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }
if ([string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)) { throw 'Hosted runner temp directory unavailable' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$runner = Join-Path $root 'build\FileSystemLab.exe'
$app = Join-Path $root 'build\WindowsSetupManager.exe'
$resolvedTemp = (Resolve-Path -LiteralPath $env:RUNNER_TEMP).Path
$volumeRoot = [IO.Path]::GetPathRoot($resolvedTemp)
if ($volumeRoot -notmatch '^[A-Za-z]:\\$') { throw 'Hosted runner temp is not on a drive-letter volume' }
$drive = [IO.DriveInfo]::new($volumeRoot)
if (!$drive.IsReady -or $drive.DriveType -ne [IO.DriveType]::Fixed -or $drive.DriveFormat -ne 'NTFS') {
    throw 'Hosted runner temp volume must be a ready local fixed NTFS volume'
}
Write-Output "Read-only filesystem check of hosted runner temp volume $volumeRoot"
& (Join-Path $framework 'csc.exe') /nologo /utf8output /codepage:65001 /platform:x64 /target:exe "/r:$app" "/out:$runner" (Join-Path $PSScriptRoot 'FileSystemLab.cs')
if ($LASTEXITCODE -ne 0) { throw 'Hosted filesystem check lab compilation failed' }
& $runner $volumeRoot
if ($LASTEXITCODE -ne 0) { throw "Hosted filesystem check lab failed with exit code $LASTEXITCODE" }
