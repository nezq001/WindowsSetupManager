using System;
using System.IO;
using System.Threading;
using Wsm;

internal static class VolumeExtentDiagnosticsTests
{
    private static readonly Guid Volume=new Guid("1ecb7f31-ac10-4fd2-9648-adf8f31255e0");
    private static void Check(bool ok,string name)
    {
        if(!ok)throw new InvalidOperationException(name);
        Console.WriteLine("PASS volume extents: "+name);
    }
    private static StorageVolumeInfo Selected()
    {
        return new StorageVolumeInfo{Name="T:\\",Kind=DriveType.Fixed,Format="NTFS",TotalBytes=4096};
    }
    private static FileSystemCheckSnapshot Snapshot()
    {
        return new FileSystemCheckSnapshot{Root="T:\\",Kind=DriveType.Fixed,FileSystem="NTFS",CapacityBytes=4096,
            SerialNumber=100,VolumeId=Volume,DeviceMapping=@"\Device\HarddiskVolume7"};
    }
    private static void Write(byte[] buffer,int index,uint disk,long start,long length)
    {
        int offset=8+24*index;
        Array.Copy(BitConverter.GetBytes(disk),0,buffer,offset,4);
        Array.Copy(BitConverter.GetBytes(start),0,buffer,offset+8,8);
        Array.Copy(BitConverter.GetBytes(length),0,buffer,offset+16,8);
    }
    private static byte[] Fixture()
    {
        var buffer=new byte[56];
        Array.Copy(BitConverter.GetBytes(2u),buffer,4);
        Write(buffer,0,3,4294967296L,2147483648L);
        Write(buffer,1,10,1099511627776L,4096L);
        return buffer;
    }
    private static TrimDescriptorRead Raw()
    {
        return new TrimDescriptorRead{Buffer=Fixture(),Returned=56};
    }
    internal static void Run()
    {
        Check(VolumeExtentDiagnostics.QueryExtents==0x00560000&&VolumeExtentDiagnostics.OutputCapacity==6152,
            "fixed native query code and 256 extent buffer");
        var buffer=Fixture();
        var extents=VolumeExtentDiagnostics.Parse(buffer,buffer.Length);
        Check(extents.Length==2&&extents[0].DiskNumber==3&&extents[0].StartingOffset==4294967296L&&extents[0].Length==2147483648L&&
            extents[1].DiskNumber==10&&extents[1].StartingOffset==1099511627776L&&extents[1].Length==4096,
            "ordered disk numbers and exact offsets/lengths beyond 32-bit");
        Check(VolumeExtentDiagnostics.Parse(buffer,55)==null&&VolumeExtentDiagnostics.Parse(buffer,57)==null&&
            VolumeExtentDiagnostics.Parse(buffer,7)==null&&VolumeExtentDiagnostics.Parse(null,56)==null,"truncated and invalid returned sizes rejected");
        Array.Copy(BitConverter.GetBytes(UInt32.MaxValue),buffer,4);
        Check(VolumeExtentDiagnostics.Parse(buffer,56)==null,"count bound before allocation");
        Array.Copy(BitConverter.GetBytes(0u),buffer,4);
        Check(VolumeExtentDiagnostics.Parse(buffer,56)==null,"zero extent count rejected");
        buffer=Fixture();Write(buffer,0,3,-1,100);
        Check(VolumeExtentDiagnostics.Parse(buffer,56)==null,"negative offset rejected");
        buffer=Fixture();Write(buffer,1,10,0,0);
        Check(VolumeExtentDiagnostics.Parse(buffer,56)==null,"zero length rejected");
        buffer=Fixture();Write(buffer,1,10,0,-1);
        Check(VolumeExtentDiagnostics.Parse(buffer,56)==null,"negative length rejected");
        buffer=Fixture();Write(buffer,1,10,Int64.MaxValue,1);
        Check(VolumeExtentDiagnostics.Parse(buffer,56)==null,"extent end integer overflow rejected");
        buffer=new byte[VolumeExtentDiagnostics.OutputCapacity];
        Array.Copy(BitConverter.GetBytes(256u),buffer,4);
        for(int index=0;index<256;index++)Write(buffer,index,1,index*4096,4096);
        Check(VolumeExtentDiagnostics.Parse(buffer,buffer.Length).Length==256,"exact bound accepted");
        int reads=0,queries=0;
        var result=VolumeExtentDiagnostics.ReadCore(Selected(),root=>{reads++;return Snapshot();},id=>{
            queries++;Check(id==Volume,"query receives exact volume GUID");return Raw();
        },CancellationToken.None);
        Check(result.Status==VolumeExtentStatus.Reported&&result.Extents.Length==2&&reads==2&&queries==1&&result.ObservedUtc.Kind==DateTimeKind.Utc,
            "verified pre/post identity");
        Check(VolumeExtentDiagnostics.Report(result,true).Contains("4294967296")&&VolumeExtentDiagnostics.Report(result,true).Contains("past disk events")&&
            VolumeExtentDiagnostics.Report(result,false).Contains("Диск Windows"),"bilingual exact report and observation limitation");
        result=VolumeExtentDiagnostics.ReadCore(Selected(),root=>Snapshot(),id=>new TrimDescriptorRead{Error=234},CancellationToken.None);
        Check(result.Status==VolumeExtentStatus.MoreData&&result.Extents.Length==0&&result.NativeError==234,"MORE_DATA distinct without partial extents");
        result=VolumeExtentDiagnostics.ReadCore(Selected(),root=>Snapshot(),id=>new TrimDescriptorRead{Error=5},CancellationToken.None);
        Check(result.Status==VolumeExtentStatus.Unavailable&&result.Extents.Length==0&&result.NativeError==5,"access failure unavailable");
        result=VolumeExtentDiagnostics.ReadCore(Selected(),root=>Snapshot(),id=>new TrimDescriptorRead{Buffer=Fixture(),Returned=31},CancellationToken.None);
        Check(result.Status==VolumeExtentStatus.InvalidDescriptor&&result.Extents.Length==0,"malformed native response unavailable");
        reads=0;
        result=VolumeExtentDiagnostics.ReadCore(Selected(),root=>{var value=Snapshot();if(++reads==2)value.SerialNumber++;return value;},id=>Raw(),CancellationToken.None);
        Check(result.Status==VolumeExtentStatus.IdentityChanged&&result.Extents.Length==0,"changed serial discards extents");
        reads=0;
        result=VolumeExtentDiagnostics.ReadCore(Selected(),root=>{var value=Snapshot();if(++reads==2)value.DeviceMapping=@"\Device\HarddiskVolume8";return value;},id=>Raw(),CancellationToken.None);
        Check(result.Status==VolumeExtentStatus.IdentityChanged&&result.Extents.Length==0,"changed mapping discards extents");
        queries=0;
        result=VolumeExtentDiagnostics.ReadCore(Selected(),root=>{var value=Snapshot();value.CapacityBytes++;return value;},id=>{queries++;return Raw();},CancellationToken.None);
        Check(result.Status==VolumeExtentStatus.IdentityChanged&&queries==0,"stale selected capacity blocks query");
        using(var cancellation=new CancellationTokenSource()){
            cancellation.Cancel();reads=0;
            result=VolumeExtentDiagnostics.ReadCore(Selected(),root=>{reads++;return Snapshot();},id=>Raw(),cancellation.Token);
            Check(result.Status==VolumeExtentStatus.Cancelled&&reads==0&&result.Extents.Length==0,"prior cancellation avoids device read");
        }
        using(var cancellation=new CancellationTokenSource()){
            reads=0;
            result=VolumeExtentDiagnostics.ReadCore(Selected(),root=>{reads++;return Snapshot();},id=>{cancellation.Cancel();return Raw();},cancellation.Token);
            Check(result.Status==VolumeExtentStatus.Cancelled&&reads==1&&result.Extents.Length==0,"cancelled native result discarded");
        }
    }
}
