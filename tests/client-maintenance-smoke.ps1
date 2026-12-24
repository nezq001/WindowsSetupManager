$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Disposable hosted runner required' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$work = Join-Path $env:RUNNER_TEMP ('winquora-client-maintenance-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
$entry = Join-Path $work 'ClientMaintenance.cs'
@'
using System;
internal static class ClientMaintenance
{
    private static int Main()
    {
        StartupManagerTests.Run();
        StartupFolderTests.Run();
        ExecutableTrustTests.Run();
        ScheduledStartupTasksTests.Run();
        ServiceManagerTests.Run();
        ServiceRuntimeTests.Run();
        ServiceEventDiagnosticsTests.Run();
        ServiceDependencyOverviewTests.Run();
        ServiceRecoveryReviewTests.Run();
        ServiceTriggerOverviewTests.Run();
        ServiceFailureOverviewTests.Run();
        StorageCleanupTests.Run();
        StorageVolumeTests.Run();
        StorageHealthTests.Run();
        StorageEventTests.Run();
        VolumeTrimDiagnosticsTests.Run();
        VolumeExtentDiagnosticsTests.Run();
        VolumeDirtyDiagnosticsTests.Run();
        LargeFileAnalyzerTests.Run();
        FileSystemCheckTests.Run();
        ComponentHealthDiagnosticsTests.Run();
        SystemFileVerificationTests.Run();
        RecoveryOverviewTests.Run();
        SystemRestorePointsTests.Run();
        Console.WriteLine("PASS client-emulation maintenance suite completed.");
        return 0;
    }
}
'@ | Set-Content -LiteralPath $entry -Encoding UTF8
$logic = @(Get-ChildItem (Join-Path $root 'core\*.cs'),(Join-Path $root 'engine\*.cs') | ForEach-Object FullName)
$tests = @('StartupManagerTests.cs','StartupFolderTests.cs','ExecutableTrustTests.cs','ScheduledStartupTasksTests.cs','ServiceManagerTests.cs','ServiceRuntimeTests.cs','ServiceEventDiagnosticsTests.cs','ServiceDependencyOverviewTests.cs','ServiceRecoveryReviewTests.cs','ServiceTriggerOverviewTests.cs','ServiceFailureOverviewTests.cs','StorageCleanupTests.cs','StorageVolumeTests.cs','StorageHealthTests.cs','StorageEventTests.cs','VolumeTrimDiagnosticsTests.cs','VolumeExtentDiagnosticsTests.cs','VolumeDirtyDiagnosticsTests.cs','LargeFileAnalyzerTests.cs','FileSystemCheckTests.cs','ComponentHealthDiagnosticsTests.cs','SystemFileVerificationTests.cs','RecoveryOverviewTests.cs','SystemRestorePointsTests.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$binary = Join-Path $work 'ClientMaintenance.exe'
& $compiler /nologo /platform:x64 /langversion:5 /utf8output /codepage:65001 "/out:$binary" /r:System.Management.dll /r:System.ServiceProcess.dll /r:System.Web.Extensions.dll /r:Microsoft.CSharp.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll $logic $tests $entry
if ($LASTEXITCODE -ne 0) { throw 'Client maintenance fixture compilation failed' }
& $binary
if ($LASTEXITCODE -ne 0) { throw 'Client maintenance suite failed' }
