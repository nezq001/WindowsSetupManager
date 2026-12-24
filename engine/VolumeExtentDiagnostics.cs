using System;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Threading;

namespace Wsm
{
    public enum VolumeExtentStatus { Reported, Unavailable, InvalidDescriptor, MoreData, IdentityChanged, Cancelled }
    public sealed class VolumeDiskExtent
    {
        public uint DiskNumber {get;internal set;}
        public long StartingOffset {get;internal set;}
        public long Length {get;internal set;}
    }
    public sealed class VolumeExtentResult
    {
        public string Root {get;internal set;}
        public Guid? VolumeId {get;internal set;}
        public string FileSystem {get;internal set;}
        public DateTime ObservedUtc {get;internal set;}
        public VolumeExtentStatus Status {get;internal set;}
        public VolumeDiskExtent[] Extents {get;internal set;}
        public int? NativeError {get;internal set;}
    }
    public static class VolumeExtentDiagnostics
    {
        // IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS (FILE_ANY_ACCESS, METHOD_BUFFERED).
        internal const uint QueryExtents=0x00560000;
        internal const int MaxExtents=256, HeaderSize=8, ExtentSize=24;
        internal const int OutputCapacity=HeaderSize+MaxExtents*ExtentSize;
        public static bool Eligible(StorageVolumeInfo volume){return VolumeTrimDiagnostics.Eligible(volume);}
        public static VolumeExtentResult Read(StorageVolumeInfo selected,CancellationToken cancellation)
        {
            return ReadCore(selected,root=>FileSystemCheck.ReadMountedVolumeIdentity(root,false),
                id=>VolumeTrimDiagnostics.QueryNative(id,QueryExtents),cancellation);
        }
        internal static VolumeExtentResult ReadCore(StorageVolumeInfo selected,Func<string,FileSystemCheckSnapshot> identity,
            Func<Guid,TrimDescriptorRead> query,CancellationToken cancellation)
        {
            if(!Eligible(selected))throw new ArgumentException("A ready local drive-letter volume is required.");
            string root=FileSystemCheck.CanonicalRoot(selected.Name);
            var result=new VolumeExtentResult{Root=root,Status=VolumeExtentStatus.Unavailable,Extents=new VolumeDiskExtent[0]};
            try{
                cancellation.ThrowIfCancellationRequested();
                var before=identity(root);
                cancellation.ThrowIfCancellationRequested();
                if(!VolumeTrimDiagnostics.MatchesSelected(before,selected,root)){
                    result.Status=VolumeExtentStatus.IdentityChanged;return result;
                }
                result.VolumeId=before.VolumeId;result.FileSystem=before.FileSystem;
                var raw=query(before.VolumeId);
                cancellation.ThrowIfCancellationRequested();
                var after=identity(root);
                cancellation.ThrowIfCancellationRequested();
                if(!before.Matches(after)){
                    result.Status=VolumeExtentStatus.IdentityChanged;return result;
                }
                if(raw==null)return result;
                if(raw.Error.HasValue){
                    result.NativeError=raw.Error;
                    if(raw.Error.Value==234)result.Status=VolumeExtentStatus.MoreData;
                    return result;
                }
                var parsed=Parse(raw.Buffer,raw.Returned);
                cancellation.ThrowIfCancellationRequested();
                if(parsed==null){result.Status=VolumeExtentStatus.InvalidDescriptor;return result;}
                result.Extents=parsed;result.Status=VolumeExtentStatus.Reported;
            }catch(OperationCanceledException){result.Status=VolumeExtentStatus.Cancelled;}
            catch(Win32Exception error){
                result.Status=cancellation.IsCancellationRequested?VolumeExtentStatus.Cancelled:VolumeExtentStatus.Unavailable;
                if(result.Status==VolumeExtentStatus.Unavailable)result.NativeError=error.NativeErrorCode;
            }catch(Exception){result.Status=cancellation.IsCancellationRequested?VolumeExtentStatus.Cancelled:VolumeExtentStatus.Unavailable;}
            finally{result.ObservedUtc=DateTime.UtcNow;}
            return result;
        }
        internal static VolumeDiskExtent[] Parse(byte[] buffer,int returned)
        {
            // x64/ARM64 native ABI: first DISK_EXTENT aligned to 8 bytes;
            // disk number DWORD, four padding bytes, two signed LARGE_INTEGERs.
            if(buffer==null||returned<HeaderSize||returned>buffer.Length||returned>OutputCapacity)return null;
            uint count=BitConverter.ToUInt32(buffer,0);
            if(count==0||count>MaxExtents||HeaderSize+(long)count*ExtentSize>returned)return null;
            var extents=new VolumeDiskExtent[(int)count];
            for(int index=0;index<extents.Length;index++){
                int offset=HeaderSize+index*ExtentSize;
                long start=BitConverter.ToInt64(buffer,offset+8),length=BitConverter.ToInt64(buffer,offset+16);
                if(start<0||length<=0||start>Int64.MaxValue-length)return null;
                extents[index]=new VolumeDiskExtent{DiskNumber=BitConverter.ToUInt32(buffer,offset),StartingOffset=start,Length=length};
            }
            return extents;
        }
        private static string T(bool en,string ru,string english){return en?english:ru;}
        public static string Report(VolumeExtentResult result,bool en)
        {
            if(result==null)throw new ArgumentNullException("result");
            var report=new StringBuilder();
            report.AppendLine(T(en,"Расположение тома на дисках","Volume disk layout")+" · "+result.Root);
            report.AppendLine(T(en,"Наблюдение (UTC) ","Observed (UTC) ")+result.ObservedUtc.ToString("u",CultureInfo.InvariantCulture));
            if(result.VolumeId.HasValue)report.AppendLine(T(en,"Идентификатор тома ","Volume identity ")+result.VolumeId.Value.ToString("D"));
            if(!String.IsNullOrEmpty(result.FileSystem))report.AppendLine(T(en,"Файловая система ","File system ")+result.FileSystem);
            switch(result.Status){
                case VolumeExtentStatus.Reported:
                    report.AppendLine(T(en,"Число участков диска ","Disk extents ")+result.Extents.Length);
                    foreach(var extent in result.Extents){
                        report.AppendLine(T(en,"Диск Windows ","Windows disk ")+extent.DiskNumber.ToString(CultureInfo.InvariantCulture)+
                            " · "+T(en,"смещение (байт) ","offset (bytes) ")+extent.StartingOffset.ToString(CultureInfo.InvariantCulture)+
                            " · "+T(en,"длина (байт) ","length (bytes) ")+extent.Length.ToString(CultureInfo.InvariantCulture));
                    }
                    break;
                case VolumeExtentStatus.MoreData:
                    report.AppendLine(T(en,"Windows требуется больший буфер. Полное расположение в пределах 256 участков не получено.",
                        "Windows requires more buffer space. The full layout within the 256-extent limit was unavailable."));break;
                case VolumeExtentStatus.IdentityChanged:
                    report.AppendLine(T(en,"Наблюдение тома изменилось. Обновите список.","Volume observation changed. Refresh the list."));break;
                case VolumeExtentStatus.InvalidDescriptor:
                    report.AppendLine(T(en,"Получен некорректный дескриптор расположения.","Invalid layout descriptor returned."));break;
                case VolumeExtentStatus.Cancelled:
                    report.AppendLine(T(en,"Чтение отменено.","Read cancelled."));break;
                default:report.AppendLine(T(en,"Расположение тома недоступно.","Volume layout unavailable."));break;
            }
            if(result.NativeError.HasValue)report.AppendLine("Win32 "+result.NativeError.Value.ToString(CultureInfo.InvariantCulture));
            report.AppendLine(T(en,"Номера дисков относятся к текущему наблюдению Windows и могут измениться. Связь с прошлыми событиями дисков не проверялась.",
                "Disk numbers describe the current Windows observation and can change. Association with past disk events requires separate evidence."));
            return report.ToString();
        }
    }
}
