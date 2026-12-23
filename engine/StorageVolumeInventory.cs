using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;

namespace Wsm
{
    public sealed class StorageVolumeInfo
    {
        public string Name { get; internal set; }
        public DriveType Kind { get; internal set; }
        public string Format { get; internal set; }
        public long? TotalBytes { get; internal set; }
        public long? FreeBytes { get; internal set; }
        public long? AvailableBytes { get; internal set; }
        public string Error { get; internal set; }
        public long? UsedBytes { get { return TotalBytes.HasValue&&FreeBytes.HasValue?(long?)(TotalBytes.Value-FreeBytes.Value):null; } }
        public double? UsedPercent { get { return TotalBytes>0&&UsedBytes.HasValue?(double?)(100.0*UsedBytes.Value/TotalBytes.Value):null; } }
    }

    public static class StorageVolumeInventory
    {
        public static StorageVolumeInfo[] Read(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var results=new List<StorageVolumeInfo>();
            foreach(var drive in DriveInfo.GetDrives())
            {
                cancellation.ThrowIfCancellationRequested();
                DriveType kind=drive.DriveType;
                if(kind!=DriveType.Fixed&&kind!=DriveType.Removable)continue;
                var result=new StorageVolumeInfo{Name=drive.Name,Kind=kind};
                try{
                    if(drive.IsReady)
                        result=FromSizes(drive.Name,kind,drive.DriveFormat,drive.TotalSize,drive.TotalFreeSpace,drive.AvailableFreeSpace);
                    else result.Error="Volume is not ready.";
                }catch(IOException error){result.Error=error.Message;}
                catch(UnauthorizedAccessException error){result.Error=error.Message;}
                catch(SecurityException error){result.Error=error.Message;}
                results.Add(result);
            }
            cancellation.ThrowIfCancellationRequested();
            return results.OrderBy(v=>v.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal static StorageVolumeInfo FromSizes(string name,DriveType kind,string format,long total,long free,long available)
        {
            var result=new StorageVolumeInfo{Name=name,Kind=kind,Format=format};
            if(total<=0||free<0||free>total||available<0||available>free){
                result.Error="Inconsistent volume size information.";return result;
            }
            result.TotalBytes=total;result.FreeBytes=free;result.AvailableBytes=available;
            return result;
        }
    }
}
