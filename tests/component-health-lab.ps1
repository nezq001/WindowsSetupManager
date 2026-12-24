# Native diagnostic-only DISM checks on a disposable hosted Windows runner.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Disposable hosted runner required'
}
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$app = Join-Path $root 'build\WindowsSetupManager.exe'
$runner = Join-Path $root 'build\ComponentHealthLab.exe'
& (Join-Path $framework 'csc.exe') /nologo /utf8output /codepage:65001 /platform:x64 /target:exe "/r:$app" "/out:$runner" (Join-Path $PSScriptRoot 'ComponentHealthLab.cs')
if ($LASTEXITCODE -ne 0) { throw 'Native component health fixture compilation failed' }
& $runner
if ($LASTEXITCODE -ne 0) { throw "Native component health fixture failed with exit code $LASTEXITCODE" }
