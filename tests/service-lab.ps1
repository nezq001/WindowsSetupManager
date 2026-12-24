# Native SCM integration with a disposable service registration. Never run on a developer workstation.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$runner = Join-Path $root 'build\ServiceLab.exe'
$fixtureApp = Join-Path $root 'build\ServiceFixture.exe'
$app = Join-Path $root 'build\WindowsSetupManager.exe'
& (Join-Path $framework 'csc.exe') /nologo /utf8output /codepage:65001 /platform:x64 /target:exe /r:System.ServiceProcess.dll "/r:$app" "/out:$runner" (Join-Path $PSScriptRoot 'ServiceLab.cs')
if ($LASTEXITCODE -ne 0) { throw 'Native service fixture runner compilation failed' }
& (Join-Path $framework 'csc.exe') /nologo /utf8output /codepage:65001 /platform:x64 /target:exe /r:System.ServiceProcess.dll "/out:$fixtureApp" (Join-Path $PSScriptRoot 'ServiceFixture.cs')
if ($LASTEXITCODE -ne 0) { throw 'Inert service fixture compilation failed' }

# Use an allowlisted name only when it is completely absent. Existing services are never modified by this lab.
$names = @('Fax','MapsBroker','RetailDemo','WMPNetworkSvc','XblAuthManager','XblGameSave','XboxNetApiSvc')
$journals = @('HKLM:\SOFTWARE\WindowsSetupManager\ServiceTransactions','HKLM:\SOFTWARE\WindowsSetupManager\ServiceRuntimeTransactions')
$backups = @(foreach ($journal in $journals) {
    if (Test-Path -LiteralPath $journal) { (Get-Item -LiteralPath $journal).GetValueNames() }
})
$name = $names | Where-Object { $_ -notin $backups -and -not (Get-Service -Name $_ -ErrorAction SilentlyContinue) } | Select-Object -First 1
if (!$name) { throw 'No absent optional-service name available for the required native fixture. Existing services remain untouched.' }
$marker = 'Winquora CI fixture ' + [Guid]::NewGuid().ToString('N')
$binary = '"' + $fixtureApp + '" ' + $name
$created = New-Service -Name $name -DisplayName $marker -BinaryPathName $binary -StartupType Manual
$created.Dispose()
try {
    foreach ($phase in @('startup-apply','startup-restore','runtime-apply','runtime-restore')) {
        & $runner $name $marker $fixtureApp $phase
        if ($LASTEXITCODE -ne 0) { throw "Cross-process native service fixture phase $phase failed with exit code $LASTEXITCODE" }
    }
    & $runner $name $marker $fixtureApp
    if ($LASTEXITCODE -ne 0) { throw "Native service fixture test failed with exit code $LASTEXITCODE" }
} finally {
    $fixture = Get-Service -Name $name -ErrorAction Stop
    try {
        $actual = Get-CimInstance -ClassName Win32_Service -Filter "Name='$name'"
        if ($fixture.DisplayName -cne $marker -or $actual.DisplayName -cne $marker -or
            $actual.PathName -cne $binary -or @($fixture.DependentServices).Count -ne 0) {
            throw 'Unexpected fixture identity; refusing cleanup'
        }
        if ($fixture.Status -eq 'Running') {
            & (Join-Path $env:SystemRoot 'System32\sc.exe') stop $name
            if ($LASTEXITCODE -ne 0) { throw 'Disposable fixture stop failed' }
            $fixture.WaitForStatus([System.ServiceProcess.ServiceControllerStatus]::Stopped,[TimeSpan]::FromSeconds(25))
        }
        if ($fixture.Status -ne 'Stopped') { throw 'Fixture has not stopped; refusing deletion' }
        foreach ($journal in $journals) {
            if ((Test-Path -LiteralPath $journal) -and $name -in (Get-Item -LiteralPath $journal).GetValueNames()) {
                throw 'Unresolved fixture backup retained for diagnosis'
            }
        }
    } finally { $fixture.Dispose() }
    & (Join-Path $env:SystemRoot 'System32\sc.exe') delete $name
    if ($LASTEXITCODE -ne 0) { throw 'Disposable fixture registration cleanup failed' }
}
