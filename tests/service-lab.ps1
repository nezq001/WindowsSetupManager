# Native SCM integration with a disposable service registration. Never run on a developer workstation.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$runner = Join-Path $root 'build\ServiceLab.exe'
$app = Join-Path $root 'build\WindowsSetupManager.exe'
& (Join-Path $framework 'csc.exe') /nologo /utf8output /codepage:65001 /platform:x64 /target:exe "/r:$app" "/out:$runner" (Join-Path $PSScriptRoot 'ServiceLab.cs')
if ($LASTEXITCODE -ne 0) { throw 'Native service fixture runner compilation failed' }

# Use an allowlisted name only when it is completely absent. Existing services are never modified by this lab.
$names = @('Fax','MapsBroker','RetailDemo','WMPNetworkSvc','XblAuthManager','XblGameSave','XboxNetApiSvc')
$journal = 'HKLM:\SOFTWARE\WindowsSetupManager\ServiceTransactions'
$backups = if (Test-Path -LiteralPath $journal) { @((Get-Item -LiteralPath $journal).GetValueNames()) } else { @() }
$name = $names | Where-Object { $_ -notin $backups -and -not (Get-Service -Name $_ -ErrorAction SilentlyContinue) } | Select-Object -First 1
if (!$name) { Write-Output 'All fixture names already registered; no existing service will be changed.'; exit 0 }
$marker = 'Winquora CI fixture ' + [Guid]::NewGuid().ToString('N')
$binary = '"' + (Join-Path $env:SystemRoot 'System32\cmd.exe') + '" /c exit 0'
$created = New-Service -Name $name -DisplayName $marker -BinaryPathName $binary -StartupType Manual
$created.Dispose()
try {
    & $runner $name $marker
    if ($LASTEXITCODE -ne 0) { throw "Native service fixture test failed with exit code $LASTEXITCODE" }
} finally {
    $fixture = Get-Service -Name $name -ErrorAction Stop
    if ($fixture.DisplayName -cne $marker -or $fixture.Status -ne 'Stopped') { throw 'Unexpected fixture identity; refusing cleanup' }
    $fixture.Dispose()
    & (Join-Path $env:SystemRoot 'System32\sc.exe') delete $name
    if ($LASTEXITCODE -ne 0) { throw 'Disposable fixture registration cleanup failed' }
}
