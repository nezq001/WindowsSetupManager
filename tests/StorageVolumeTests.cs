using System;
using System.IO;
using System.Linq;
using System.Threading;
using Wsm;

internal static class StorageVolumeTests
{
    private static void Check(bool value,string label)
    {
        if(!value)throw new InvalidOperationException(label);
        Console.WriteLine("PASS storage volumes: "+label);
    }
    internal static void Run()
    {
        var volume=StorageVolumeInventory.FromSizes(@"C:\",DriveType.Fixed,"NTFS",1000,250,200);
        Check(volume.UsedBytes==750&&volume.UsedPercent==75&&volume.AvailableBytes==200,"used space and current-user available bytes stay distinct");
        Check(StorageVolumeInventory.FromSizes(@"C:\",DriveType.Fixed,"NTFS",1000,1001,1000).UsedBytes==null,"invalid free size is not displayed");
        Check(StorageVolumeInventory.FromSizes(@"C:\",DriveType.Fixed,"NTFS",1000,200,201).AvailableBytes==null,"invalid available size is not displayed");
        Check(StorageVolumeInventory.FromSizes(@"C:\",DriveType.Fixed,"NTFS",0,0,0).UsedPercent==null,"zero capacity does not generate a ratio");
        try{StorageVolumeInventory.Read(new CancellationToken(true));throw new InvalidOperationException("Cancellation was ignored.");}
        catch(OperationCanceledException){Check(true,"pre-cancelled volume inventory");}
        var actual=StorageVolumeInventory.Read(CancellationToken.None);
        Check(actual.Any(v=>v.Kind==DriveType.Fixed&&v.TotalBytes.HasValue),"live read-only local fixed-volume capacity");
        Check(actual.All(v=>!v.UsedPercent.HasValue||(v.UsedPercent>=0&&v.UsedPercent<=100&&v.AvailableBytes<=v.FreeBytes)),"live volume size ratios are consistent");
    }
}
