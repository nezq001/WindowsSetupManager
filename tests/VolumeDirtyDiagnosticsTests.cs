using System;
using System.IO;
using System.Threading;
using Wsm;

internal static class VolumeDirtyDiagnosticsTests
{
    private static readonly Guid Id = new Guid("2a497c8d-b211-439e-8e32-d4a80f32a9bc");
    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Console.WriteLine("PASS filesystem dirty flag: " + label);
    }
    private static StorageVolumeInfo Selected()
    {
        return new StorageVolumeInfo { Name = "T:\\", Kind = DriveType.Fixed, Format = "NTFS", TotalBytes = 100000 };
    }
    private static FileSystemCheckSnapshot Identity()
    {
        return new FileSystemCheckSnapshot { Root = "T:\\", Kind = DriveType.Fixed, FileSystem = "NTFS", CapacityBytes = 100000,
            SerialNumber = 12, VolumeId = Id, DeviceMapping = @"\Device\HarddiskVolume7" };
    }
    private static TrimDescriptorRead Raw(uint flags)
    {
        return new TrimDescriptorRead { Buffer = BitConverter.GetBytes(flags), Returned = sizeof(uint) };
    }
    internal static void Run()
    {
        Check(VolumeDirtyDiagnostics.QueryDirty == 0x00090078, "fixed native query code");
        var volume = Selected();
        Check(VolumeDirtyDiagnostics.Eligible(volume), "ready local NTFS eligible");
        volume.Format = "FAT32";
        Check(!VolumeDirtyDiagnostics.Eligible(volume), "unsupported filesystem excluded");
        volume.Format = "NTFS"; volume.Kind = DriveType.Network;
        Check(!VolumeDirtyDiagnostics.Eligible(volume), "network volume excluded");
        int reads = 0, queries = 0;
        var result = VolumeDirtyDiagnostics.ReadCore(Selected(), root => { reads++; return Identity(); }, id =>
        {
            Check(id == Id, "query binds exact GUID"); queries++; return Raw(0u);
        }, CancellationToken.None);
        Check(reads == 2 && queries == 1 && result.Status == VolumeDirtyStatus.Reported && result.Dirty == false && result.Flags == 0u,
            "clear flag uses two exact identity observations");
        Check(VolumeDirtyDiagnostics.Report(result, true).Contains("Dirty flag is clear") &&
            VolumeDirtyDiagnostics.Report(result, false).Contains("Флаг не установлен"), "clear report bilingual");
        result = VolumeDirtyDiagnostics.ReadCore(Selected(), root => Identity(), id => Raw(0x80000001u), CancellationToken.None);
        Check(result.Status == VolumeDirtyStatus.Reported && result.Dirty == true && result.Flags == 0x80000001u &&
            VolumeDirtyDiagnostics.Report(result, true).Contains("0x80000001"), "dirty bit distinct from preserved reserved bits");
        result = VolumeDirtyDiagnostics.ReadCore(Selected(), root => Identity(), id => Raw(0x80000002u), CancellationToken.None);
        Check(result.Dirty == false && result.Flags == 0x80000002u, "reserved bits do not imply dirty");
        result = VolumeDirtyDiagnostics.ReadCore(Selected(), root => Identity(), id => new TrimDescriptorRead { Error = 5 }, CancellationToken.None);
        Check(result.Status == VolumeDirtyStatus.Unavailable && !result.Dirty.HasValue && result.NativeError == 5, "native failure leaves flag unknown");
        result = VolumeDirtyDiagnostics.ReadCore(Selected(), root => Identity(), id => new TrimDescriptorRead { Buffer = new byte[3], Returned = 3 }, CancellationToken.None);
        Check(result.Status == VolumeDirtyStatus.InvalidResponse && !result.Flags.HasValue, "truncated response rejected");
        result = VolumeDirtyDiagnostics.ReadCore(Selected(), root => Identity(), id => new TrimDescriptorRead { Buffer = new byte[4], Returned = 5 }, CancellationToken.None);
        Check(result.Status == VolumeDirtyStatus.InvalidResponse && !result.Flags.HasValue, "oversized claimed response rejected");
        reads = 0;
        result = VolumeDirtyDiagnostics.ReadCore(Selected(), root => { var value = Identity(); if (++reads == 2) value.SerialNumber++; return value; },
            id => Raw(1), CancellationToken.None);
        Check(result.Status == VolumeDirtyStatus.IdentityChanged && !result.Flags.HasValue, "changed serial discards response");
        queries = 0;
        result = VolumeDirtyDiagnostics.ReadCore(Selected(), root => { var value = Identity(); value.CapacityBytes++; return value; },
            id => { queries++; return Raw(1); }, CancellationToken.None);
        Check(result.Status == VolumeDirtyStatus.IdentityChanged && queries == 0, "stale volume preview avoids native query");
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel(); reads = 0;
            result = VolumeDirtyDiagnostics.ReadCore(Selected(), root => { reads++; return Identity(); }, id => Raw(1), cancellation.Token);
            Check(result.Status == VolumeDirtyStatus.Cancelled && reads == 0 && !result.Flags.HasValue, "pre-cancel avoids reads");
        }
        using (var cancellation = new CancellationTokenSource())
        {
            result = VolumeDirtyDiagnostics.ReadCore(Selected(), root => Identity(), id => { cancellation.Cancel(); return Raw(1); }, cancellation.Token);
            Check(result.Status == VolumeDirtyStatus.Cancelled && !result.Flags.HasValue, "cancelled native observation discarded");
        }
    }
}
