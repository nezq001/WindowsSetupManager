using System;
using System.IO;
using System.Linq;
using System.Threading;
using Wsm;

internal static class VolumeTrimDiagnosticsTests
{
    private static readonly Guid Volume = new Guid("1ecb7f31-ac10-4fd2-9648-adf8f31255e0");

    private static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException(label);
        Console.WriteLine("PASS volume TRIM diagnostics: " + label);
    }

    private static StorageVolumeInfo VolumeInfo(string format = "NTFS")
    { return new StorageVolumeInfo { Name = "T:\\", Kind = DriveType.Fixed, Format = format, TotalBytes = 1024L * 1024 * 1024 }; }

    private static FileSystemCheckSnapshot Snapshot(string format = "NTFS", Guid? id = null)
    {
        return new FileSystemCheckSnapshot { Root = "T:\\", Kind = DriveType.Fixed, FileSystem = format, SerialNumber = 34,
            CapacityBytes = 1024L * 1024 * 1024, VolumeId = id ?? Volume, DeviceMapping = @"\Device\HarddiskVolume7" };
    }

    private static byte[] Descriptor(byte enabled, uint version = 12, uint size = 12, int length = 12)
    {
        var buffer = new byte[length];
        if (length >= 9) { Array.Copy(BitConverter.GetBytes(version), 0, buffer, 0, 4); Array.Copy(BitConverter.GetBytes(size), 0, buffer, 4, 4); buffer[8] = enabled; }
        return buffer;
    }

    private static TrimDescriptorRead Response(byte enabled)
    { return new TrimDescriptorRead { Buffer = Descriptor(enabled), Returned = 12 }; }

    internal static void Run()
    {
        var input = VolumeTrimDiagnostics.NativeQueryBytes();
        Check(VolumeTrimDiagnostics.QueryProperty == 0x002D1400 && input.Length == 12 &&
            BitConverter.ToUInt32(input, 0) == 8 && BitConverter.ToUInt32(input, 4) == 0 && input.Skip(8).All(b => b == 0), "fixed property-only query code and native payload");
        Check(VolumeTrimDiagnostics.NativeVolumePath(Volume) == @"\\?\Volume{1ecb7f31-ac10-4fd2-9648-adf8f31255e0}", "exact mounted-volume GUID device path");
        Check(VolumeTrimDiagnostics.ParseDescriptor(Descriptor(1), 12) == true && VolumeTrimDiagnostics.ParseDescriptor(Descriptor(0), 12) == false,
            "valid native boolean distinguishes enabled and disabled");
        Check(VolumeTrimDiagnostics.ParseDescriptor(Descriptor(2), 12) == null && VolumeTrimDiagnostics.ParseDescriptor(new byte[8], 8) == null &&
            VolumeTrimDiagnostics.ParseDescriptor(Descriptor(1, 8, 12), 12) == null && VolumeTrimDiagnostics.ParseDescriptor(Descriptor(1, 12, 20), 12) == null &&
            VolumeTrimDiagnostics.ParseDescriptor(Descriptor(1, 16, 12), 12) == null && VolumeTrimDiagnostics.ParseDescriptor(Descriptor(1), 13) == null,
            "malformed lengths, descriptor header and boolean fail closed");
        Check(VolumeTrimDiagnostics.ParseDescriptor(Descriptor(1, 16, 16, 16), 16) == true, "bounded forward descriptor fields preserve documented leading boolean");
        Check(!VolumeTrimDiagnostics.Eligible(new StorageVolumeInfo { Name = "Z:\\", Kind = DriveType.Network, Format = "NTFS", TotalBytes = 100 }) &&
            !VolumeTrimDiagnostics.Eligible(new StorageVolumeInfo { Name = @"T:\alias", Kind = DriveType.Fixed, Format = "NTFS", TotalBytes = 100 }) &&
            !VolumeTrimDiagnostics.Eligible(new StorageVolumeInfo { Name = "T:\\", Kind = DriveType.Fixed, Format = "NTFS", TotalBytes = 0 }),
            "network, non-root and unavailable volumes cannot be queried");
        Check(VolumeTrimDiagnostics.Eligible(VolumeInfo("ReFS")) && !FileSystemCheck.Eligible(VolumeInfo("ReFS")), "device property query independent of CHKDSK filesystem support");

        int observations = 0, queries = 0;
        var result = VolumeTrimDiagnostics.ReadCore(VolumeInfo(), root => { observations++; return Snapshot(); }, id =>
        { queries++; Check(id == Volume, "query uses verified exact volume GUID"); return Response(1); }, CancellationToken.None);
        Check(result.Status == VolumeTrimStatus.Reported && result.TrimEnabled == true && result.VolumeId == Volume && observations == 2 && queries == 1 &&
            result.ObservedUtc.Kind == DateTimeKind.Utc, "reported value requires before and after observations of the same volume");
        var disabled = VolumeTrimDiagnostics.ReadCore(VolumeInfo(), root => Snapshot(), id => Response(0), CancellationToken.None);
        Check(disabled.Status == VolumeTrimStatus.Reported && disabled.TrimEnabled == false && VolumeTrimDiagnostics.Report(disabled, true).Contains("TRIM disabled"), "explicit disabled value preserved in report");
        var unsupported = VolumeTrimDiagnostics.ReadCore(VolumeInfo(), root => Snapshot(), id => new TrimDescriptorRead { Error = 50 }, CancellationToken.None);
        Check(unsupported.Status == VolumeTrimStatus.Unavailable && unsupported.TrimEnabled == null && unsupported.NativeError == 50 &&
            VolumeTrimDiagnostics.Report(unsupported, true).Contains("unavailable"), "native provider error exposes unavailable state and code");
        var invalid = VolumeTrimDiagnostics.ReadCore(VolumeInfo(), root => Snapshot(), id => new TrimDescriptorRead { Buffer = Descriptor(2), Returned = 12 }, CancellationToken.None);
        Check(invalid.Status == VolumeTrimStatus.InvalidDescriptor && invalid.TrimEnabled == null, "invalid native metadata never becomes disabled status");
        observations = 0;
        var changed = VolumeTrimDiagnostics.ReadCore(VolumeInfo(), root => ++observations == 1 ? Snapshot() : Snapshot(id: Guid.NewGuid()), id => Response(1), CancellationToken.None);
        Check(changed.Status == VolumeTrimStatus.IdentityChanged && changed.TrimEnabled == null && observations == 2, "replacement volume discards otherwise valid device property");
        queries = 0;
        var mismatched = VolumeTrimDiagnostics.ReadCore(VolumeInfo(), root => Snapshot("FAT32"), id => { queries++; return Response(1); }, CancellationToken.None);
        Check(mismatched.Status == VolumeTrimStatus.IdentityChanged && queries == 0, "stale volume inventory refuses native property request");
        var alias = VolumeTrimDiagnostics.ReadCore(VolumeInfo(), root => { var snapshot = Snapshot(); snapshot.DeviceMapping = @"\??\T:\other"; return snapshot; },
            id => { queries++; return Response(1); }, CancellationToken.None);
        Check(alias.Status == VolumeTrimStatus.IdentityChanged && queries == 0, "direct volume mapping required before querying device");
        observations = 0;
        var cancelled = VolumeTrimDiagnostics.ReadCore(VolumeInfo(), root => { observations++; return Snapshot(); }, id => Response(1), new CancellationToken(true));
        Check(cancelled.Status == VolumeTrimStatus.Cancelled && observations == 0 && cancelled.TrimEnabled == null, "pre-cancellation avoids volume and device reads");
        using (var cancellation = new CancellationTokenSource())
        {
            observations = 0;
            var late = VolumeTrimDiagnostics.ReadCore(VolumeInfo(), root => { observations++; return Snapshot(); }, id => { cancellation.Cancel(); return Response(1); }, cancellation.Token);
            Check(late.Status == VolumeTrimStatus.Cancelled && late.TrimEnabled == null && observations == 1, "cancelled device response discarded before follow-up identity read");
        }
        Check(VolumeTrimDiagnostics.Report(result, false).Contains("TRIM включён") && VolumeTrimDiagnostics.Report(result, true).Contains("delete-notification configuration"), "bilingual report distinguishes storage property from Windows notification configuration");
    }
}
