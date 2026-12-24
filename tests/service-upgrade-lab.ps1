param([Parameter(Mandatory)][ValidateSet('11','15')][string]$Release)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'GitHub-hosted runner required' }
$hash = @{
    '11' = '6abca47016b0f80668121555bf2e81568a6e58af13c155cc7774816a5be9e173'
    '15' = '3d6c8dddaceb13a60a3160c0ef45871f24a51222ce3aeef561c49c9164254b31'
}
$id = [Guid]::NewGuid().ToString('N')

$folder = Join-Path $env:RUNNER_TEMP "service-upgrade-$id"
$old = New-Item -ItemType Directory -Path (Join-Path $folder 'legacy') -Force
$new = New-Item -ItemType Directory -Path (Join-Path $folder 'candidate')
$archive = Join-Path $folder 'portable.zip'
Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/nezq001/WindowsSetupManager/releases/download/v0.1.0-alpha.$Release/WindowsSetupManager-Portable-x64.zip" -OutFile $archive
if ((Get-FileHash -LiteralPath $archive).Hash -ine $hash[$Release]) { throw 'Published ZIP hash mismatch' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('WindowsSetupManager.exe'), (Join-Path $old.FullName 'WindowsSetupManager.exe'))
} finally { $zip.Dispose() }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../build/WindowsSetupManager.exe') -Destination $new.FullName
foreach ($dir in @($old,$new)) {
    $flags = @()
    if ($dir.Name -eq 'legacy') { $flags += "/define:OLD$Release" }
    $app = Join-Path $dir.FullName 'WindowsSetupManager.exe'
    $runner = Join-Path $dir.FullName 'ServiceUpgradeLab.exe'
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 @flags "/r:$app" "/out:$runner" (Join-Path $PSScriptRoot 'ServiceUpgradeLab.cs')
    if ($LASTEXITCODE -ne 0) { throw 'Fixture compilation failed' }
}
$fixtureApp = Join-Path $folder 'ServiceFixture.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /r:System.ServiceProcess.dll "/out:$fixtureApp" (Join-Path $PSScriptRoot 'ServiceFixture.cs')
if ($LASTEXITCODE) { throw 'Inert fixture compilation failed' }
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
    function Invoke-Phase($dir,$phase) {
        $runner = Join-Path $dir.FullName 'ServiceUpgradeLab.exe'
        $lines = @(& $runner $name $marker $fixtureApp $phase $Release)
        if ($LASTEXITCODE -ne 0 -or "PASS alpha.$Release $phase" -cnotin $lines) { throw "Failed phase $phase $lines" }
        $lines
    }
    Invoke-Phase $old 'startup-apply'
    if ($Release -eq '11') {
        Invoke-Phase $new 'refuse'
        # Restore only the exact inert fixture whose original mode was Manual.
        $actual = Get-CimInstance Win32_Service -Filter "Name='$name'"
        if ($actual.DisplayName -cne $marker -or $actual.PathName -cne $binary -or $actual.StartMode -ne 'Disabled' -or $actual.State -ne 'Stopped' -or
            @( (Get-Service -Name $name).DependentServices ).Count -ne 0) { throw 'Refusing fixture configuration change' }
        Set-Service -Name $name -StartupType Manual -ErrorAction Stop
        Invoke-Phase $new 'finalize'
    } else {
        Invoke-Phase $new 'startup-restore'
        Invoke-Phase $old 'runtime-apply'
        Invoke-Phase $new 'runtime-restore'
    }

} finally {
    $fixture = Get-Service -Name $name -ErrorAction Stop
    try {
        $actual = Get-CimInstance -ClassName Win32_Service -Filter "Name='$name'"
        if ($fixture.DisplayName -cne $marker -or $actual.DisplayName -cne $marker -or
            $actual.PathName -cne $binary -or @($fixture.DependentServices).Count -ne 0) {
            throw 'Unexpected fixture identity; refusing cleanup'
        }
        foreach ($journal in $journals) {
            if ((Test-Path -LiteralPath $journal) -and $name -in (Get-Item -LiteralPath $journal).GetValueNames()) {
                throw 'Unresolved fixture backup retained for diagnosis'
            }
        }
        if ($fixture.Status -eq 'Running') {
            & (Join-Path $env:SystemRoot 'System32\sc.exe') stop $name
            if ($LASTEXITCODE -ne 0) { throw 'Disposable fixture stop failed' }
            $fixture.WaitForStatus([System.ServiceProcess.ServiceControllerStatus]::Stopped,[TimeSpan]::FromSeconds(25))
        }
        if ($fixture.Status -ne 'Stopped') { throw 'Fixture has not stopped; refusing deletion' }
    } finally { $fixture.Dispose() }
    & (Join-Path $env:SystemRoot 'System32\sc.exe') delete $name
    if ($LASTEXITCODE -ne 0) { throw 'Disposable fixture registration cleanup failed' }
}
