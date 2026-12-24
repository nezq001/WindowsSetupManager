using System;
using System.IO;
using System.Linq;
using System.Threading;
using Wsm;

internal static class FileSystemLab
{
    private static void Check(bool value,string label)
    {
        if(!value)throw new InvalidOperationException(label);
        Console.WriteLine("PASS hosted filesystem check: "+label);
    }
    public static int Main(string[] args)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            !FileSystemCheck.Administrator||args.Length!=1)return 2;
        string runnerTemp=Environment.GetEnvironmentVariable("RUNNER_TEMP");
        if(String.IsNullOrWhiteSpace(runnerTemp))return 2;
        string root=Path.GetPathRoot(runnerTemp);
        if(root==null||root.Length!=3||root[1]!=':'||root[2]!='\\'||!String.Equals(root,args[0],StringComparison.OrdinalIgnoreCase))
            return 2;
        var volume=StorageVolumeInventory.Read(CancellationToken.None)
            .Single(item=>String.Equals(item.Name,root,StringComparison.OrdinalIgnoreCase));
        Check(volume.Kind==DriveType.Fixed&&String.Equals(volume.Format,"NTFS",StringComparison.OrdinalIgnoreCase)&&
            FileSystemCheck.Eligible(volume),"explicit hosted runner temp volume is ready local NTFS");
        var preview=FileSystemCheck.Prepare(volume);
        Check(preview.Root==root.ToUpperInvariant()&&preview.Kind==DriveType.Fixed&&
            preview.VolumeId!=Guid.Empty&&preview.CapacityBytes==volume.TotalBytes.Value,"native volume identity prepared");
        var trim=VolumeTrimDiagnostics.Read(volume,CancellationToken.None);
        Check(trim.VolumeId==preview.VolumeId&&(trim.Status==VolumeTrimStatus.Reported||trim.Status==VolumeTrimStatus.Unavailable)&&
            (trim.Status==VolumeTrimStatus.Reported)==trim.TrimEnabled.HasValue,"native read-only TRIM query binds the exact hosted volume and returns truthful availability");
        Console.WriteLine("Native device TRIM status: "+trim.Status+"; indicator: "+(trim.TrimEnabled.HasValue?trim.TrimEnabled.Value.ToString():"unavailable")+"; code: "+trim.NativeError);
        var layout=VolumeExtentDiagnostics.Read(volume,CancellationToken.None);
        Check(layout.VolumeId==preview.VolumeId&&(layout.Status==VolumeExtentStatus.Reported||layout.Status==VolumeExtentStatus.Unavailable||
            layout.Status==VolumeExtentStatus.MoreData)&&(layout.Status==VolumeExtentStatus.Reported)==(layout.Extents.Length>0),
            "native disk extent observation binds exact hosted volume and reports complete or unavailable layout");
        Console.WriteLine("Native volume disk extents: "+layout.Status+"; extents: "+layout.Extents.Length+"; disk numbers: "+layout.Extents.Select(e=>e.DiskNumber).Distinct().Count());
        var dirty=VolumeDirtyDiagnostics.Read(volume,CancellationToken.None);
        Check(dirty.VolumeId==preview.VolumeId&&dirty.Status==VolumeDirtyStatus.Reported&&dirty.Dirty.HasValue&&dirty.Flags.HasValue,
            "native read-only dirty flag query binds the exact hosted NTFS volume and returns a DWORD");
        Console.WriteLine("Native filesystem dirty flag: "+dirty.Dirty.Value+"; flags: 0x"+dirty.Flags.Value.ToString("X8"));
        var result=FileSystemCheck.Run(preview,CancellationToken.None);
        Console.WriteLine("Native process outcome: "+result.Outcome+"; raw exit code: "+
            (result.ExitCode.HasValue?result.ExitCode.Value.ToString():"unavailable")+
            "; stdout chars: "+result.StandardOutput.Length+"; stderr chars: "+result.StandardError.Length);
        Check(result.ProcessStarted&&result.ProcessExited&&result.Outcome==FileSystemCheckOutcome.Completed&&
            result.ExitCode.HasValue&&result.OutputComplete,"real read-only CHKDSK process completed and output drained");
        Check(!String.IsNullOrWhiteSpace(result.StandardOutput)||!String.IsNullOrWhiteSpace(result.StandardError),
            "native CHKDSK returned captured status output");
        Check(result.VolumeVerifiedAfterExit,"same hosted volume identity reverified after exit");
        return 0;
    }
}
