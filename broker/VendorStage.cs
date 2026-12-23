using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Wsm
{
    // The user-owned inbox is untrusted. Only content copied into the protected
    // machine workspace and independently checked may reach SetupAPI.
    internal static class VendorStage
    {
        private const long MaxBytes=4L*1024*1024*1024;
        private const int MaxManifest=8*1024*1024, MaxFiles=12000;
        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);

        internal sealed class Entry
        {
            public string RelativePath, Hash;
            public long Size;
        }
        internal sealed class Request
        {
            public string Vendor, Instance, Inf, Class;
            public Entry[] Files;
        }

        internal static bool ValidTicket(string key)
        {
            return key!=null && key.Length==64 && Regex.IsMatch(key,@"\A[0-9a-f]{64}\z",RegexOptions.CultureInvariant);
        }

        private static string Hex(byte[] bytes){return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();}
        private static string Decode(string encoded,int max)
        {
            if(String.IsNullOrEmpty(encoded)||encoded.Length>max*8)throw new InvalidDataException("Invalid vendor manifest field.");
            byte[] bytes=Convert.FromBase64String(encoded);
            if(!String.Equals(encoded,Convert.ToBase64String(bytes),StringComparison.Ordinal))
                throw new InvalidDataException("Noncanonical manifest field.");
            string value=Utf8.GetString(bytes);
            if(value.Length==0||value.Length>max||value.Any(Char.IsControl))
                throw new InvalidDataException("Invalid vendor manifest text.");
            return value;
        }
        internal static string RelativePath(string path)
        {
            if(String.IsNullOrEmpty(path)||path.Length>512||path.IndexOf('\\')>=0||Path.IsPathRooted(path))
                throw new InvalidDataException("Invalid relative vendor path.");
            foreach(string part in path.Split('/'))
                if(String.IsNullOrWhiteSpace(part)||part=="."||part==".."||part.EndsWith(".")||part.EndsWith(" ")||
                    part.IndexOfAny(Path.GetInvalidFileNameChars())>=0||part.Any(Char.IsControl)||
                    Regex.IsMatch(part,@"\A(?:CON|NUL|PRN|AUX|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|\z)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                    throw new InvalidDataException("Unsafe vendor path.");
            return path;
        }

        internal static Request Parse(byte[] bytes,string ticket)
        {
            if(!ValidTicket(ticket)||bytes==null||bytes.Length<10||bytes.Length>MaxManifest)
                throw new InvalidDataException("Invalid vendor ticket or manifest size.");
            using(var sha=SHA256.Create()) if(Hex(sha.ComputeHash(bytes))!=ticket)throw new InvalidDataException("Vendor manifest digest changed.");
            string[] lines=Utf8.GetString(bytes).Split('\n');
            bool legacy=lines[0]=="WSM-VENDOR-1";
            int firstFile=legacy?4:5;
            if(lines.Length<firstFile+2||lines.Length>MaxFiles+firstFile+1||
                (!legacy&&lines[0]!="WSM-VENDOR-2")||lines[lines.Length-1]!="")
                throw new InvalidDataException("Invalid vendor manifest format.");
            var request=new Request{Vendor=lines[1],Instance=Decode(lines[2],512),Inf=RelativePath(Decode(lines[3],512)),
                Class=legacy?"Display":Decode(lines[4],64)};
            if((legacy&&request.Vendor!="NVIDIA"&&request.Vendor!="AMD")||
                !VendorSignature.ClassAllowed(request.Vendor,request.Class)||
                !VendorSignature.HardwareVendorMatches(request.Vendor,request.Instance)||
                !request.Inf.EndsWith(".inf",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid vendor device, class or INF.");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var entries=new List<Entry>();
            string previous=null;
            long size=0;
            for(int i=firstFile;i<lines.Length-1;i++){
                string[] fields=lines[i].Split(' ');
                long length;
                if(fields.Length!=3||!ValidTicket(fields[0])||!Int64.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out length)||
                    length<0||length>MaxBytes||fields[1]!=length.ToString(CultureInfo.InvariantCulture))
                    throw new InvalidDataException("Invalid vendor file record.");
                string name=RelativePath(Decode(fields[2],512));
                if(!names.Add(name)||(previous!=null&&StringComparer.Ordinal.Compare(previous,name)>=0))
                    throw new InvalidDataException("Duplicate or unsorted vendor file record.");
                previous=name;
                size=checked(size+length);
                if(size>MaxBytes)throw new InvalidDataException("Vendor package exceeds size limit.");
                entries.Add(new Entry{RelativePath=name,Hash=fields[0],Size=length});
            }
            if(!entries.Any(x=>x.RelativePath==request.Inf))
                throw new InvalidDataException("Selected INF is absent from manifest.");
            request.Files=entries.ToArray();
            return request;
        }

        // Verify every ancestor and the final open disk handle. A racing rename,
        // hard link, junction or symbolic link cannot provide a different file
        // under the approved path. The stream denies write/delete sharing.
        private static void CheckDirectories(string path)
        {
            string absolute=Path.GetFullPath(path);
            for(string current=absolute;current!=null;current=Path.GetDirectoryName(current)){
                FileAttributes flags=File.GetAttributes(current);
                if((flags&FileAttributes.Directory)==0||(flags&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Unexpected vendor directory.");
                if(String.Equals(current,Path.GetPathRoot(current),StringComparison.OrdinalIgnoreCase))break;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DiskInfo {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;
            public uint Volume,HighSize,LowSize,Links,HighIndex,LowIndex;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern SafeFileHandle CreateFileW(string file,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file,out DiskInfo info);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file,StringBuilder path,uint size,uint flags);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern uint GetFileType(SafeFileHandle file);

        private static FileStream OpenRegular(string path)
        {
            string full=Path.GetFullPath(path);
            CheckDirectories(Path.GetDirectoryName(full));
            if(!Regex.IsMatch(full,@"\A[A-Za-z]:\\",RegexOptions.CultureInvariant))
                throw new InvalidDataException("Local disk paths required.");
            string expected=@"\\?\"+full;
            var handle=CreateFileW(expected,0x80000000,1,IntPtr.Zero,3,0x00200000|0x08000000,IntPtr.Zero);
            if(handle.IsInvalid){int error=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(error);}
            try{
                DiskInfo info;
                if(GetFileType(handle)!=1||!GetFileInformationByHandle(handle,out info)||
                    (info.Attributes&((uint)FileAttributes.ReparsePoint|(uint)FileAttributes.Directory))!=0||info.Links!=1)
                    throw new InvalidDataException("Expected a regular non-linked vendor file.");
                var resolved=new StringBuilder(32768);
                uint size=GetFinalPathNameByHandleW(handle,resolved,(uint)resolved.Capacity,0);
                if(size==0||size>=resolved.Capacity||!String.Equals(expected,resolved.ToString(),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Vendor file path changed.");
                return new FileStream(handle,FileAccess.Read);
            }catch{handle.Dispose();throw;}
        }

        internal static byte[] ReadBoundedRegular(string path,int limit)
        {
            using(var stream=OpenRegular(path)){
                if(stream.Length<1||stream.Length>limit)throw new InvalidDataException("Manifest size limit.");
                var bytes=new byte[(int)stream.Length];
                int read=0;
                while(read<bytes.Length){
                    int count=stream.Read(bytes,read,bytes.Length-read);
                    if(count==0)throw new EndOfStreamException("Incomplete manifest.");
                    read+=count;
                }
                if(stream.ReadByte()!=-1)throw new InvalidDataException("Manifest length changed.");
                return bytes;
            }
        }

        private static Request ReadManifest(string source,string ticket)
        {
            CheckDirectories(source);
            return Parse(ReadBoundedRegular(Path.Combine(source,"manifest.txt"),MaxManifest),ticket);
        }

        internal static string CheckSelection(Request request,string instance,string hash)
        {
            string actual=request.Files.Single(entry=>entry.RelativePath==request.Inf).Hash;
            if(String.IsNullOrWhiteSpace(instance)||hash==null||hash.Length!=64||!ValidTicket(hash.ToLowerInvariant())||
                !String.Equals(instance,request.Instance,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(hash,actual,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Selected device or INF differs from vendor manifest.");
            return actual;
        }

        internal static Request VerifySnapshot(string source,string work,string ticket,bool protect=false)
        {
            Request request=ReadManifest(source,ticket);
            CopySnapshot(source,work,request,protect);
            return request;
        }

        private static void CopySnapshot(string source,string work,Request request,bool protect)
        {
            CheckDirectories(source);
            CheckDirectories(work);
            if(protect)DriverBackup.VerifyProtection(work,true);
            string payload=Path.Combine(source,"payload");
            CheckDirectories(payload);
            string snapshot=Path.Combine(work,"payload");
            DriverBackup.NewDirectory(snapshot,protect);
            byte[] buffer=new byte[65536];
            foreach(var entry in request.Files){
                string relative=entry.RelativePath.Replace('/',Path.DirectorySeparatorChar);
                string from=Path.Combine(payload,relative);
                string to=Path.Combine(snapshot,relative);
                DriverBackup.CreatePackageDirectories(snapshot,entry.RelativePath,protect);
                using(var input=OpenRegular(from))
                using(var output=DriverBackup.NewFile(to,protect))
                using(var sha=SHA256.Create()){
                    if(input.Length!=entry.Size)throw new InvalidDataException("Vendor file length changed.");
                    long total=0;
                    while(total<entry.Size){
                        int count=input.Read(buffer,0,(int)Math.Min(buffer.Length,entry.Size-total));
                        if(count==0)throw new EndOfStreamException("Incomplete vendor package file.");
                        total+=count;
                        sha.TransformBlock(buffer,0,count,buffer,0);
                        output.Write(buffer,0,count);
                    }
                    if(input.ReadByte()!=-1)throw new InvalidDataException("Vendor file grew during copy.");
                    sha.TransformFinalBlock(buffer,0,0);
                    if(Hex(sha.Hash)!=entry.Hash)throw new InvalidDataException("Vendor file digest changed.");
                }
                if(protect)DriverBackup.VerifyProtection(to,false);
            }
        }

        private static string LiveMatch(Request request,string inf)
        {
            using(var query=new ManagementObjectSearcher(@"root\cimv2","SELECT DeviceID,HardwareID,CompatibleID,PNPClass FROM Win32_PnPEntity WHERE Present=True"))
            using(var rows=query.Get()) foreach(ManagementObject row in rows) using(row){
                string instance=row["DeviceID"] as string;
                string cls=row["PNPClass"] as string;
                var hardwareIds=row["HardwareID"] as string[]??new string[0];
                var compatibleIds=row["CompatibleID"] as string[]??new string[0];
                if(!String.Equals(instance,request.Instance,StringComparison.OrdinalIgnoreCase)||
                    !String.Equals(cls,request.Class,StringComparison.OrdinalIgnoreCase)||
                    !VendorSignature.DeviceAllowed(request.Vendor,cls,instance,hardwareIds,compatibleIds))continue;
                string match=InfModels.MatchingId(inf,hardwareIds.Where(id=>VendorSignature.HardwareVendorMatches(request.Vendor,id)).ToArray());
                if(match!=null)return match;
            }
            throw new InvalidDataException("No matching present device / Активное совместимое устройство не найдено.");
        }

        private static string Source(string ticket)
        {
            if(!ValidTicket(ticket))throw new ArgumentException("Invalid vendor ticket.");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WindowsSetupManager","VendorPrepared",ticket);
        }

        // Inspect the digest-bound manifest for the plan preview. The payload and
        // the live device are independently rechecked before the package is staged.
        internal static string DescribeSelected(string ticket,string expectedInstance,string expectedHash)
        {
            var request=ReadManifest(Source(ticket),ticket);
            string hash=CheckSelection(request,expectedInstance,expectedHash);
            return request.Vendor+" / "+request.Class+"\n"+request.Inf+"\nSHA256: "+hash;
        }

        internal static PreparedDriver StageSelected(string ticket,string expectedInstance,string expectedHash)
        {
            return Stage(ticket,expectedInstance,expectedHash,false);
        }

        internal static void Run(string ticket)
        {
            Stage(ticket,null,null,true);
        }

        private static PreparedDriver Stage(string ticket,string expectedInstance,string expectedHash,bool confirm)
        {
            string source=Source(ticket);
            var request=ReadManifest(source,ticket);
            string hash=confirm?request.Files.Single(entry=>entry.RelativePath==request.Inf).Hash:
                CheckSelection(request,expectedInstance,expectedHash);
            string root=DriverStage.WorkspaceRoot();
            string work=Path.Combine(root,"vendor-stage-"+Guid.NewGuid().ToString("N"));
            DriverBackup.NewDirectory(work,true);
            try{
                CopySnapshot(source,work,request,true);
                string inf=Path.Combine(work,"payload",request.Inf.Replace('/',Path.DirectorySeparatorChar));
                if(!VendorSignature.VendorInfMatches(inf,request.Vendor,request.Class))
                    throw new InvalidDataException("INF class, provider or catalog signature invalid.");
                string hardware=LiveMatch(request,inf);
                if(confirm){
                    DriverHost.Confirm(DriverHost.T("Подготовить подписанный драйвер в Driver Store?","Stage the signed driver in Driver Store?")+"\n\n"+
                        request.Vendor+" / "+request.Class+"\n"+request.Instance+"\n"+hardware+"\n"+request.Inf+"\n\n"+
                        DriverHost.T("Будет добавлен только пакет. Выберите устройство и драйвер для установки отдельно после подготовки.",
                            "Only the package will be staged. Select the device and driver separately after staging."));
                }
                LiveMatch(request,inf);
                PreparedDriver prepared=DriverStage.PublishVerifiedInf(inf);
                if(!String.Equals(prepared.Hash,hash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Published INF differs from vendor manifest.");
                return prepared;
            }finally{
                DriverBackup.TrustedParent(root);
                DriverBackup.VerifyProtection(root,true);
                DriverBackup.CheckCleanupTree(work);
                Directory.Delete(work,true);
            }
        }
    }
}
