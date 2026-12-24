param([switch]$Package,[switch]$Test,[switch]$Sign,[string]$PublisherPin,[string]$ManifestPin,
      [string]$TimestampUrl='https://timestamp.digicert.com')
$ErrorActionPreference = "Stop"
Set-Location -LiteralPath $PSScriptRoot
$fx = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$compiler = Join-Path $fx "csc.exe"
if (!(Test-Path $compiler)) { throw "Windows x64 .NET Framework compiler missing" }
New-Item -ItemType Directory -Force build | Out-Null
$refs = @("System.Management.dll","System.ServiceProcess.dll","System.Web.Extensions.dll","Microsoft.CSharp.dll","System.Xaml.dll","System.Security.dll","System.Windows.Forms.dll","System.Drawing.dll","System.IO.Compression.dll","System.IO.Compression.FileSystem.dll")
foreach ($w in @("PresentationFramework","PresentationCore","WindowsBase","UIAutomationTypes")) { $refs += Join-Path $fx "WPF\$w.dll" }
$options = @("/nologo","/platform:x64","/langversion:5","/optimize+","/utf8output","/codepage:65001") + @($refs | ForEach-Object {"/reference:$_"})
$logic = @(Get-ChildItem core/*.cs, engine/*.cs | ForEach-Object FullName)
$window = @(Get-ChildItem ui/*.cs | ForEach-Object FullName)
& $compiler @options /target:winexe /win32manifest:packaging/app.manifest /win32icon:branding/Winluma.ico /out:build/WindowsSetupManager.exe @logic @window
if ($LASTEXITCODE -ne 0) {throw "Application compilation failed"}

$broker = @(Get-ChildItem broker/*.cs | ForEach-Object FullName)
$shared = @("core\AssemblyInfo.cs", "engine\DriverTicket.cs", "engine\DriverBatch.cs", "engine\DriverMixedBatch.cs", "engine\DriverNative.cs", "engine\DriverJournal.cs", "engine\InfModels.cs", "engine\VendorSignature.cs", "engine\Cabinet.cs") | ForEach-Object {Join-Path $PSScriptRoot $_}
& $compiler @options /target:winexe /win32manifest:packaging/driver-host.manifest /win32icon:branding/Winluma.ico /out:build/Wsm.DriverHost.exe @shared @broker
if ($LASTEXITCODE -ne 0) {throw "Driver broker compilation failed"}
& (Join-Path $PSScriptRoot "packaging\get-extractor.ps1")
if ($Test) {
    $coreTests = @(
        "CoreTests.cs", "ProfileLibraryTests.cs", "ProfileOptimizationTests.cs", "GamingDiagnosticsTests.cs",
        "DeveloperTests.cs", "StartupManagerTests.cs", "StartupFolderTests.cs", "ExecutableTrustTests.cs", "ScheduledStartupTasksTests.cs", "OptionalAppTests.cs", "ServiceManagerTests.cs", "ServiceRuntimeTests.cs", "ServiceEventDiagnosticsTests.cs", "ServiceDependencyOverviewTests.cs", "ServiceRecoveryReviewTests.cs", "ServiceTriggerOverviewTests.cs", "ServiceFailureOverviewTests.cs",
        "StorageCleanupTests.cs", "StorageVolumeTests.cs", "StorageHealthTests.cs", "StorageEventTests.cs", "VolumeTrimDiagnosticsTests.cs", "VolumeExtentDiagnosticsTests.cs", "VolumeDirtyDiagnosticsTests.cs", "LargeFileAnalyzerTests.cs", "FileSystemCheckTests.cs", "ComponentHealthDiagnosticsTests.cs", "SystemFileVerificationTests.cs", "RecoveryOverviewTests.cs", "SystemRestorePointsTests.cs", "DriverJournalTests.cs", "UnifiedScanTests.cs",
        "VendorSourcesTests.cs", "MixedDriverTests.cs"
    ) | ForEach-Object { Join-Path $PSScriptRoot (Join-Path "tests" $_) }
    & $compiler @options /target:exe /out:build/CoreTests.exe @logic @coreTests
    if ($LASTEXITCODE -ne 0) {throw "Test compilation failed"}
    & .\build\CoreTests.exe
    if ($LASTEXITCODE -ne 0) {throw "Core tests failed"}
    & $compiler @options /target:exe /main:DriverBrokerTests /out:build/DriverBrokerTests.exe @shared @broker (Join-Path $PSScriptRoot "tests\DriverBrokerTests.cs") (Join-Path $PSScriptRoot "tests\VendorStageTests.cs") (Join-Path $PSScriptRoot "tests\DriverBackupTests.cs")
    if ($LASTEXITCODE -ne 0) {throw "Driver broker test compilation failed"}
    & .\build\DriverBrokerTests.exe
    if ($LASTEXITCODE -ne 0) {throw "Driver broker tests failed"}
    # This test loads the app assembly through reflection. Its own process releases
    # the executable before the installer and portable archive are created.
    $testShell = (Get-Process -Id $PID).Path
    & $testShell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot "tests\vendor-archive.ps1") -ApplicationPath (Join-Path $PSScriptRoot "build\WindowsSetupManager.exe")
    if ($LASTEXITCODE -ne 0) {throw "Vendor archive tests failed"}
}
if ($Sign) {
    if (!$Package -or $PublisherPin -notmatch '^[0-9a-f]{64}$' -or $ManifestPin -notmatch '^[0-9a-f]{64}$' -or $PublisherPin -eq $ManifestPin) {
        throw 'Signing requires -Package and two distinct SHA-256 certificate pins.'
    }
    $version=(Get-Item build/WindowsSetupManager.exe).VersionInfo.ProductVersion
    if ($version -cnotmatch '^\d+\.\d+\.\d+(-(beta|rc)\.\d+)?$') {throw 'Invalid update version'}
    $pins='namespace Wsm { internal static class UpdatePins { internal const string Publisher="' + $PublisherPin.ToLowerInvariant() + '", Manifest="' + $ManifestPin.ToLowerInvariant() + '"; } }'
    Set-Content build/UpdatePins.cs -Value $pins -Encoding ASCII
    $helper="build/Wsm.Update-$version.exe"
    & $compiler @options /target:winexe /win32manifest:packaging/driver-host.manifest /win32icon:branding/Winluma.ico "/out:$helper" @shared core\ReleaseEngine.cs updater\UpdateHost.cs build\UpdatePins.cs
    if ($LASTEXITCODE) {throw 'Updater compilation failed'}
    & ./packaging/authenticode.ps1 -Files @('build/WindowsSetupManager.exe','build/Wsm.DriverHost.exe',$helper) -Pin $PublisherPin -TimestampUrl $TimestampUrl
}
if ($Package) {
    New-Item -ItemType Directory -Force dist | Out-Null
    $iscc = (Get-Command ISCC.exe -ErrorAction Ignore).Source
    if (!$iscc) {
        $iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe","${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") | Where-Object {Test-Path $_} | Select-Object -First 1
    }
    if (!$iscc) {throw "Install Inno Setup 6 to generate Setup"}
    $defines=@()
    if ($Sign) { $defines+='/DSignedBuild' }
    & $iscc /Qp @defines packaging/setup.iss
    if ($LASTEXITCODE -ne 0) {throw "Installer compilation failed"}
    if ($Sign) {
        & ./packaging/authenticode.ps1 -Files 'dist/Winluma-Setup-x64.exe' -Pin $PublisherPin -TimestampUrl $TimestampUrl
    }
    $brandDir=Join-Path $PSScriptRoot 'build\branding'
    New-Item -ItemType Directory -Force -Path $brandDir | Out-Null
    Copy-Item -LiteralPath branding/Winluma.png,branding/Winluma.ico -Destination $brandDir -Force
    if(@(Get-ChildItem -LiteralPath $brandDir -Force).Count -ne 2){throw 'Unexpected Portable brand assets.'}
    Compress-Archive -Force -LiteralPath build/WindowsSetupManager.exe, build/extractor, README.md, README.en.md, build/branding, LICENSE -DestinationPath dist/Winluma-Portable-x64.zip
    $sums = Get-FileHash -Algorithm SHA256 -LiteralPath dist/Winluma-Setup-x64.exe, dist/Winluma-Portable-x64.zip | ForEach-Object {"$($_.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($_.Path))"}
    $sums | Set-Content -Encoding ASCII dist/SHA256SUMS.txt
    if ($Sign) {
        $release=@{Directory='dist'; Version=$version; ManifestPin=$ManifestPin; PublisherPin=$PublisherPin}
        & ./packaging/sign-release.ps1 -Mode Sign @release
        & ./packaging/sign-release.ps1 -Mode Verify @release
    }
}
