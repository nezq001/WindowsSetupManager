param([ValidateRange(1,30)][int]$Iterations = 10)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$runner = Join-Path $root 'build\CoreTests.exe'
if (!(Test-Path -LiteralPath $runner -PathType Leaf)) { throw 'Build the isolated core tests first' }
$logs = Join-Path $root 'build\stress'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$durations = @()
for ($iteration = 1; $iteration -le $Iterations; $iteration++) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $lines = & $runner 2>&1
    $exit = $LASTEXITCODE
    $watch.Stop()
    $lines | Set-Content -LiteralPath (Join-Path $logs ('iteration-{0:D2}.txt' -f $iteration)) -Encoding UTF8
    if ($exit -ne 0) {
        $lines | Select-Object -Last 35 | Write-Output
        throw "Isolated test iteration $iteration failed (exit $exit)"
    }
    $checks = @($lines | Select-String '^PASS ' -CaseSensitive).Count
    if ($checks -lt 1) { throw "No PASS evidence from iteration $iteration" }
    $durations += $watch.Elapsed.TotalSeconds
    Write-Output ("PASS maintenance stress iteration {0}/{1}: {2} assertions, {3:N2}s" -f $iteration,$Iterations,$checks,$watch.Elapsed.TotalSeconds)
}
$average = ($durations | Measure-Object -Average).Average
Write-Output ("PASS {0} consecutive complete isolated suites, average {1:N2}s" -f $Iterations,$average)
