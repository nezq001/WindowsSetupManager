# Read-only Windows x64 engine probe; reports only counts and elapsed times.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$work = Join-Path ([IO.Path]::GetTempPath()) ('WSM-Engine-' + [guid]::NewGuid())
New-Item -Type Directory -Path $work | Out-Null
try {
    $source = Join-Path $work Probe.cs
    $binary = Join-Path $work Probe.exe
    @"
using System;
using System.Linq;
using System.Diagnostics;
using Wsm;
class ReadOnlyProbe {
    static int Main() {
        string[] sections = {"drivers","services","startup","network","apps","software","repair","diagnostics","storage","privacy","security","home"};
        foreach(var section in sections) {
            var timer=Stopwatch.StartNew();
            string report=SystemEngine.Read(section,true);
            if(string.IsNullOrWhiteSpace(report)) return 1;
            if(section=="security"){
                if(!report.Contains("Antivirus")||!report.Contains("Firewall")||report.IndexOf("wscapi.dll",StringComparison.OrdinalIgnoreCase)>=0)
                    throw new Exception("Security status missing or leaked native loader failure.");
                foreach(var value in new int?[]{null,-1,4})
                    if(SystemEngine.SecurityStatusText(value,true)!="Unavailable")
                        throw new Exception("Unknown security provider result must stay unavailable.");
            }
            var lines=report.Split(new[]{Environment.NewLine},StringSplitOptions.None);
            var actions=SystemEngine.Actions(section,true);
            if(actions.Any(a=>string.IsNullOrWhiteSpace(a.Id)||string.IsNullOrWhiteSpace(a.Detail))) return 2;
            Console.WriteLine("{0,-12} {1,5} lines   {2,2} unavailable   {3} ms",section,lines.Length,lines.Count(l=>l.StartsWith("Unavailable")),timer.ElapsedMilliseconds);
        }
        var disks=StorageHealthInventory.Read(System.Threading.CancellationToken.None);
        if(disks.Disks==null||disks.Disks.Length>64||disks.Disks.Any(d=>(d.ReliabilityState==StorageReliabilityState.Available)!=(d.Reliability!=null)))return 9;
        Console.WriteLine("physical health: {0} disks, {1} with associated counters, partial={2}, provider={3}",disks.Disks.Length,
            disks.Disks.Count(d=>d.Reliability!=null),disks.IsPartial,disks.InventoryError??"available");
        var serviceEvents=ServiceEventDiagnostics.Read("EventLog",System.Threading.CancellationToken.None);
        if(serviceEvents.Matches==null||serviceEvents.Reviewed>2000||serviceEvents.Matches.Length>100||
            serviceEvents.Matches.Any(e=>(e.Level!=2&&e.Level!=3)||e.TimeUtc<serviceEvents.WindowStartUtc||e.TimeUtc>serviceEvents.WindowEndUtc))return 10;
        Console.WriteLine("service events: {0} reviewed, {1} selected, status={2}, partial={3}",serviceEvents.Reviewed,
            serviceEvents.Matches.Length,serviceEvents.Status,serviceEvents.IsPartial);
        var triggers=ServiceTriggerOverview.Read("EventLog",System.Threading.CancellationToken.None);
        if(triggers.Records==null||triggers.Records.Length>512||
            (triggers.Status!=ServiceTriggerReadStatus.Available&&triggers.Records.Length!=0))return 12;
        Console.WriteLine("service triggers: {0} records, status={1}",triggers.Records.Length,triggers.Status);
        var failurePolicy=ServiceFailureOverview.Read("EventLog",System.Threading.CancellationToken.None);
        if((failurePolicy.Status==ServiceFailureReadStatus.Available&&(failurePolicy.Policy==null||!failurePolicy.NonCrashFailures.HasValue))||
            (failurePolicy.Policy!=null&&(failurePolicy.Policy.Actions==null||failurePolicy.Policy.Actions.Length>1024)))return 14;
        Console.WriteLine("service failure policy: {0} actions, status={1}, flag available={2}",failurePolicy.Policy==null?0:failurePolicy.Policy.Actions.Length,
            failurePolicy.Status,failurePolicy.NonCrashFailures.HasValue);
        var storageEvents=StorageEventDiagnostics.Read(System.Threading.CancellationToken.None);
        if(storageEvents.Events==null||storageEvents.Reviewed>200||storageEvents.Events.Length>storageEvents.Reviewed||
            storageEvents.Events.Any(e=>e.Level<1||e.Level>3||e.TimeUtc<storageEvents.WindowStartUtc||e.TimeUtc>storageEvents.WindowEndUtc))return 11;
        Console.WriteLine("storage events: {0} reviewed, {1} matched, status={2}, partial={3}",storageEvents.Reviewed,
            storageEvents.Events.Length,storageEvents.Status,storageEvents.IsPartial);
        var restorePoints=SystemRestorePoints.Read(System.Threading.CancellationToken.None);
        if(restorePoints.Points==null||restorePoints.Points.Length>1024||
            (restorePoints.CanPrepare&&(!restorePoints.ClientWindows||!restorePoints.Administrator||restorePoints.Status!=RestorePointInventoryStatus.Complete)))return 13;
        Console.WriteLine("system restore inventory: {0} points, status={1}, client={2}, administrator={3}",restorePoints.Points.Length,
            restorePoints.Status,restorePoints.ClientWindows,restorePoints.Administrator);
        var startupFolder=StartupFolderManager.List(System.Threading.CancellationToken.None);
        if(startupFolder.Entries==null||(!startupFolder.IsAvailable&&startupFolder.Entries.Any(e=>e.CanDisable||e.CanRestore)))return 17;
        Console.WriteLine("startup folder: {0} entries, available={1}, limited={2}",startupFolder.Entries.Length,startupFolder.IsAvailable,startupFolder.IsLimited);
        var startupTasks=ScheduledStartupTasks.Read(System.Threading.CancellationToken.None);
        if(startupTasks.Entries==null||startupTasks.TasksReviewed>2048||startupTasks.FoldersReviewed>512||
            startupTasks.Entries.Length+startupTasks.OtherTasks!=startupTasks.TasksReviewed)return 18;
        Console.WriteLine("startup tasks: {0} entries, {1} reviewed tasks, {2} folders, status={3}",startupTasks.Entries.Length,
            startupTasks.TasksReviewed,startupTasks.FoldersReviewed,startupTasks.Status);
        var trimVolume=StorageVolumeInventory.Read(System.Threading.CancellationToken.None).FirstOrDefault(VolumeTrimDiagnostics.Eligible);
        if(trimVolume!=null){
            var trim=VolumeTrimDiagnostics.Read(trimVolume,System.Threading.CancellationToken.None);
            if((trim.Status==VolumeTrimStatus.Reported)!=trim.TrimEnabled.HasValue)return 15;
            Console.WriteLine("device TRIM: status={0}, indicator={1}, native error={2}",trim.Status,trim.TrimEnabled.HasValue?trim.TrimEnabled.Value.ToString():"unavailable",trim.NativeError);
            var layout=VolumeExtentDiagnostics.Read(trimVolume,System.Threading.CancellationToken.None);
            if(layout.Extents==null||layout.Extents.Length>256||
                (layout.Status==VolumeExtentStatus.Reported)!=(layout.Extents.Length>0))return 16;
            Console.WriteLine("volume disk extents: status={0}, extents={1}, disk numbers={2}",layout.Status,layout.Extents.Length,layout.Extents.Select(e=>e.DiskNumber).Distinct().Count());
        }
        var dirtyVolume=StorageVolumeInventory.Read(System.Threading.CancellationToken.None).FirstOrDefault(VolumeDirtyDiagnostics.Eligible);
        if(dirtyVolume!=null){
            var dirty=VolumeDirtyDiagnostics.Read(dirtyVolume,System.Threading.CancellationToken.None);
            if((dirty.Status==VolumeDirtyStatus.Reported)!=dirty.Dirty.HasValue)return 19;
            Console.WriteLine("filesystem dirty flag: status={0}, indicator={1}, native error={2}",dirty.Status,
                dirty.Dirty.HasValue?dirty.Dirty.Value.ToString():"unavailable",dirty.NativeError);
        }
        try { SystemEngine.Read("home",true,new System.Threading.CancellationToken(true)); return 8; } catch(OperationCanceledException) {}
        try { SystemEngine.Run("not-permitted",true); return 3; } catch(ArgumentException) {}
        if(Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted"){
            string readiness=SystemEngine.CheckWinGet(true);
            if(readiness.StartsWith("WinGet ") && readiness.Contains("matches the Microsoft catalog"))
                Console.WriteLine("WinGet readiness: verified source and client version");
            else if(readiness.StartsWith("Could not verify WinGet.") && readiness.Contains("Microsoft App Installer"))
                Console.WriteLine("WinGet readiness: source unavailable, diagnostic returned");
            else return 20;
        }
        try { SystemEngine.ExecutePackage("outside-allowlist","install",true); return 4; } catch(ArgumentException) {}
        try { SystemEngine.ExecutePackage(SystemEngine.PackageIds[0],"unknown",true); return 5; } catch(ArgumentException) {}
        try { SystemEngine.Read("unknown",true); return 6; } catch(ArgumentException) {}
        try { SystemEngine.Run("skip.unknown",true); return 7; } catch(InvalidOperationException) {}
        return 0;
    }
}
"@ | Set-Content -LiteralPath $source -Encoding UTF8
    $files = @(Get-ChildItem (Join-Path $project 'engine\*.cs'),(Join-Path $project 'core\*.cs') | ForEach-Object FullName)
    & $compiler /nologo /platform:x64 "/out:$binary" /r:System.Management.dll /r:Microsoft.CSharp.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll $files $source
    if ($LASTEXITCODE -ne 0) { throw "Compiler exit code $LASTEXITCODE" }
    & $binary
    if ($LASTEXITCODE -ne 0) { throw "Probe exit code $LASTEXITCODE" }
}
finally {
    foreach ($item in @($source,$binary)) {
        if ($item -and (Test-Path -LiteralPath $item)) { Remove-Item -LiteralPath $item }
    }
    [IO.Directory]::Delete($work)
}
