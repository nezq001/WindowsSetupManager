# Execute SFC /verifyonly solely on a disposable GitHub-hosted runner.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$app = Join-Path $root 'build\WindowsSetupManager.exe'
$runner = Join-Path $root 'build\SystemFileVerificationLab.exe'
& $compiler /nologo /utf8output /codepage:65001 /platform:x64 /target:exe "/r:$app" "/out:$runner" (Join-Path $PSScriptRoot 'SystemFileVerificationLab.cs')
if ($LASTEXITCODE -ne 0) { throw 'Hosted SFC verification fixture compilation failed' }
& $runner
if ($LASTEXITCODE -ne 0) { throw "Hosted SFC verification failed with exit code $LASTEXITCODE" }
