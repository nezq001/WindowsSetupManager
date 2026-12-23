using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Wsm
{
    // Back up the exact active package from Windows' protected FileRepository before
    // allowing any selected device change. No installer or backup file is executed.
    internal static class DriverBackup
    {
        internal static string RootPath { get { return DriverBatch.BackupRoot; } }
        private const long PackageLimit=4L*1024*1024*1024, BatchLimit=32L*1024*1024*1024, Reserve=1024L*1024*1024;
        private const int FileLimit=16000, ManifestLimit=24*1024*1024;
        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        private static readonly SecurityIdentifier Admin=new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null);
        private static readonly SecurityIdentifier SystemSid=new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null);
        private static readonly SecurityIdentifier InstallerSid=new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

        private sealed class Entry
        {
            internal string Relative,Hash;
            internal long Size;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes { internal int Size; internal IntPtr Descriptor; internal int Inherit; }
        [StructLayout(LayoutKind.Sequential)]
        private struct DiskInfo {
            internal uint Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Creation,Access,Write;
            internal uint Volume,HighSize,LowSize,Links,HighIndex,LowIndex;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool CreateDirectoryW(string name,ref SecurityAttributes attributes);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern SafeFileHandle CreateFileW(string file,uint access,uint share,ref SecurityAttributes security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern SafeFileHandle CreateFileW(string file,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out DiskInfo info);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern uint GetFileType(SafeFileHandle handle);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder path,uint capacity,uint flags);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool SetupGetInfDriverStoreLocationW(string inf,IntPtr platform,string locale,StringBuilder path,int capacity,out int required);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        private static extern bool SetupGetInfPublishedNameW(string inf,StringBuilder path,int capacity,out int required);

        private static bool Eq(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        private static string Hex(byte[] bytes){return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();}
        private static bool IsHash(string value){return value!=null&&Regex.IsMatch(value,@"\A[0-9a-f]{64}\z");}
        private static string Hash(byte[] bytes){using(var sha=SHA256.Create())return Hex(sha.ComputeHash(bytes));}
        private static string Encode(string text){return Convert.ToBase64String(Utf8.GetBytes(text));}
        private static string Decode(string text){
            string value=Utf8.GetString(Convert.FromBase64String(text));
            if(Encode(value)!=text)throw new InvalidDataException("Noncanonical backup path.");
            return VendorStage.RelativePath(value);
        }

        private static void RegularDirectories(string path){
            for(string current=Path.GetFullPath(path);current!=null;current=Path.GetDirectoryName(current)){
                FileAttributes flags=File.GetAttributes(current);
                if((flags&FileAttributes.Directory)==0||(flags&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Unsafe backup directory: "+current);
                if(Eq(current,Path.GetPathRoot(current)))break;
            }
        }
        private static bool Trusted(SecurityIdentifier sid){return sid.Equals(Admin)||sid.Equals(SystemSid);}
        // The CommonApplicationData directory normally permits users to create their
        // own children. It must not grant them permission to remove or replace ours.
        internal static void TrustedParent(string path){
            RegularDirectories(path);
            const FileSystemRights alter=FileSystemRights.Delete|FileSystemRights.DeleteSubdirectoriesAndFiles|
                FileSystemRights.TakeOwnership|FileSystemRights.ChangePermissions;
            for(string dir=Path.GetFullPath(path);dir!=null;dir=Path.GetDirectoryName(dir)){
                var acl=Directory.GetAccessControl(dir,AccessControlSections.Access|AccessControlSections.Owner);
                var owner=(SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier));
                if(!Trusted(owner)&&!owner.Equals(InstallerSid))throw new InvalidDataException("Untrusted backup ancestor owner: "+dir);
                foreach(FileSystemAccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier))){
                    if(rule.AccessControlType==AccessControlType.Allow&&(rule.PropagationFlags&PropagationFlags.InheritOnly)==0&&
                        (rule.FileSystemRights&alter)!=0&&!Trusted((SecurityIdentifier)rule.IdentityReference)&&!rule.IdentityReference.Equals(InstallerSid))
                        throw new InvalidDataException("Unsafe backup ancestor permissions: "+dir);
                }
                if(Eq(dir,Path.GetPathRoot(dir)))break;
            }
        }
        private static InheritanceFlags Inheritance(bool directory){
            return directory?InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit:InheritanceFlags.None;
        }
        private static FileSystemSecurity RestrictedAcl(bool directory){
            FileSystemSecurity acl=directory?(FileSystemSecurity)new DirectorySecurity():new FileSecurity();
            acl.SetOwner(Admin);
            acl.SetAccessRuleProtection(true,false);
            foreach(var sid in new[]{Admin,SystemSid})
                acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,Inheritance(directory),
                    PropagationFlags.None,AccessControlType.Allow));
            return acl;
        }
        internal static void VerifyProtection(string path,bool directory){
            var acl=directory?(FileSystemSecurity)Directory.GetAccessControl(path,AccessControlSections.Access|AccessControlSections.Owner):
                File.GetAccessControl(path,AccessControlSections.Access|AccessControlSections.Owner);
            if(!acl.AreAccessRulesProtected||!Trusted((SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier))))
                throw new InvalidDataException("Unprotected backup path: "+path);
            var rules=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
            if(rules.Length!=2||!rules.Any(r=>r.IdentityReference.Equals(Admin))||!rules.Any(r=>r.IdentityReference.Equals(SystemSid))||
                rules.Any(r=>!Trusted((SecurityIdentifier)r.IdentityReference)||r.AccessControlType!=AccessControlType.Allow||
                    r.FileSystemRights!=FileSystemRights.FullControl||r.IsInherited||r.InheritanceFlags!=Inheritance(directory)||r.PropagationFlags!=PropagationFlags.None))
                throw new InvalidDataException("Unsafe backup permissions: "+path);
        }
        internal static void NewDirectory(string path,bool protect,bool allowExisting=false){
            if(!protect){Directory.CreateDirectory(path);return;}
            var bytes=RestrictedAcl(true).GetSecurityDescriptorBinaryForm();
            var pin=GCHandle.Alloc(bytes,GCHandleType.Pinned);
            try{
                var sa=new SecurityAttributes{Size=Marshal.SizeOf(typeof(SecurityAttributes)),Descriptor=pin.AddrOfPinnedObject()};
                if(!CreateDirectoryW(path,ref sa)){
                    int error=Marshal.GetLastWin32Error();
                    if(!allowExisting||error!=183)throw new Win32Exception(error,"Cannot create driver backup directory.");
                }
            }finally{pin.Free();}
            RegularDirectories(path);VerifyProtection(path,true);
        }
        internal static FileStream NewFile(string path,bool protect){
            if(!protect)return new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            var bytes=RestrictedAcl(false).GetSecurityDescriptorBinaryForm();
            var pin=GCHandle.Alloc(bytes,GCHandleType.Pinned);
            try{
                var sa=new SecurityAttributes{Size=Marshal.SizeOf(typeof(SecurityAttributes)),Descriptor=pin.AddrOfPinnedObject()};
                var handle=CreateFileW(@"\\?\"+path,0x40000000,0,ref sa,1,0x80,IntPtr.Zero);
                if(handle.IsInvalid){int error=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(error,"Cannot write driver backup file.");}
                return new FileStream(handle,FileAccess.Write);
            }finally{pin.Free();}
        }
        internal static FileStream OpenRegular(string path,bool unique){
            string full=Path.GetFullPath(path);RegularDirectories(Path.GetDirectoryName(full));
            if(!Regex.IsMatch(full,@"\A[A-Za-z]:\\"))throw new InvalidDataException("Local backup disk required.");
            string expected=@"\\?\"+full;
            var handle=CreateFileW(expected,0x80000000,1,IntPtr.Zero,3,0x00200000|0x08000000,IntPtr.Zero);
            if(handle.IsInvalid){int error=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(error);}
            try{
                DiskInfo info;
                if(GetFileType(handle)!=1||!GetFileInformationByHandle(handle,out info)||
                    (info.Attributes&((uint)FileAttributes.Directory|(uint)FileAttributes.ReparsePoint))!=0||
                    (unique&&info.Links!=1))throw new InvalidDataException("Unsafe backup file: "+path);
                var final=new StringBuilder(32768);
                uint size=GetFinalPathNameByHandleW(handle,final,(uint)final.Capacity,0);
                if(size==0||size>=final.Capacity||!Eq(expected,final.ToString()))throw new InvalidDataException("Backup file path changed.");
                return new FileStream(handle,FileAccess.Read);
            }catch{handle.Dispose();throw;}
        }
        private static string Digest(string path,bool unique){
            using(var input=OpenRegular(path,unique))using(var sha=SHA256.Create())return Hex(sha.ComputeHash(input));
        }
        private static byte[] ReadBounded(string path,int limit,bool protect){
            if(protect)VerifyProtection(path,false);
            using(var input=OpenRegular(path,true)){
                if(input.Length<1||input.Length>limit)throw new InvalidDataException("Backup manifest size.");
                var bytes=new byte[(int)input.Length];
                int offset=0;
                while(offset<bytes.Length){int read=input.Read(bytes,offset,bytes.Length-offset);if(read==0)throw new EndOfStreamException();offset+=read;}
                return bytes;
            }
        }
        private static void WriteDurable(string path,byte[] bytes,bool protect){
            using(var output=NewFile(path,protect)){output.Write(bytes,0,bytes.Length);output.Flush(true);}
            if(protect)VerifyProtection(path,false);
        }

        private static string Full(string directory,string relative){return Path.Combine(directory,relative.Replace('/',Path.DirectorySeparatorChar));}
        private static Entry[] Inventory(string directory,bool protect){
            RegularDirectories(directory);
            var files=new List<Entry>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var remaining=new Stack<string>();
            remaining.Push("");
            long size=0;
            while(remaining.Count>0){
                string folder=remaining.Pop();
                string path=Full(directory,folder);
                if(protect)VerifyProtection(path,true);
                foreach(string name in Directory.EnumerateFileSystemEntries(path)){
                    string relative=VendorStage.RelativePath((folder.Length==0?"":folder+"/")+Path.GetFileName(name));
                    if(!seen.Add(relative)||seen.Count>FileLimit)throw new InvalidDataException("Driver backup file count or duplicate path.");
                    var flags=File.GetAttributes(name);
                    if((flags&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Driver backup package contains a reparse point.");
                    if((flags&FileAttributes.Directory)!=0){remaining.Push(relative);continue;}
                    if(protect)VerifyProtection(name,false);
                    long length=new FileInfo(name).Length;
                    size=checked(size+length);
                    if(size>PackageLimit)throw new InvalidDataException("Driver backup package exceeds the size limit.");
                    files.Add(new Entry{Relative=relative,Size=length});
                }
            }
            if(files.Count==0)throw new InvalidDataException("Empty driver backup package.");
            return files.OrderBy(e=>e.Relative,StringComparer.Ordinal).ToArray();
        }
        internal static void CreatePackageDirectories(string parent,string relative,bool protect){
            var dir=Path.GetDirectoryName(Full(parent,relative));
            if(Eq(dir,parent))return;
            if(!Directory.Exists(dir)){
                string ancestor=dir.Substring(parent.Length+1).Replace(Path.DirectorySeparatorChar,'/');
                CreatePackageDirectories(parent,ancestor,protect);
                NewDirectory(dir,protect);
            }
            if(protect)VerifyProtection(dir,true);
        }
        private static string StoredInf(DriverCandidate candidate){
            string name=VendorStage.RelativePath(candidate.CurrentInf);
            if(Path.GetFileName(name)!=name||!name.EndsWith(".inf",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid published original INF.");
            var published=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"INF",name);
            var path=new StringBuilder(32768);
            int needed;
            if(!SetupGetInfDriverStoreLocationW(published,IntPtr.Zero,null,path,path.Capacity,out needed))throw new Win32Exception();
            string inf=Path.GetFullPath(path.ToString());
            string store=Path.Combine(Environment.SystemDirectory,"DriverStore","FileRepository");
            RegularDirectories(Path.GetDirectoryName(inf));
            if(!Eq(Path.GetDirectoryName(Path.GetDirectoryName(inf)),store)||
                !SetupGetInfPublishedNameW(inf,path,path.Capacity,out needed)||
                !(Eq(path.ToString(),name)||Eq(path.ToString(),published)))
                throw new InvalidDataException("Unexpected driver store location.");
            if(!Eq(Digest(published,false),candidate.CurrentHash)||!Eq(Digest(inf,false),candidate.CurrentHash)||
                !VendorSignature.InfMatches(inf,DriverTicket.ClassName(candidate.ClassGuid)))
                throw new InvalidDataException("Original driver package identity or signature changed.");
            return inf;
        }

        // The protection flag permits isolated file-tree tests without elevation.
        // Only the broker's Create method is a production entry point.
        internal static string SnapshotPackage(string sourceInf,string item,DriverCandidate candidate,bool protect,long expectedSize=-1){
            if(!Eq(Digest(sourceInf,false),candidate.CurrentHash))throw new InvalidDataException("Original INF hash changed.");
            string source=Path.GetDirectoryName(sourceInf);
            string name=VendorStage.RelativePath(Path.GetFileName(sourceInf));
            string payload=Path.Combine(item,"payload");
            var entries=Inventory(source,false);
            if(expectedSize>=0&&entries.Sum(e=>e.Size)!=expectedSize)throw new InvalidDataException("Original driver package size changed.");
            NewDirectory(payload,protect);
            byte[] buffer=new byte[65536];
            foreach(var entry in entries){
                string to=Full(payload,entry.Relative);
                CreatePackageDirectories(payload,entry.Relative,protect);
                using(var input=OpenRegular(Full(source,entry.Relative),false))
                using(var output=NewFile(to,protect))
                using(var sha=SHA256.Create()){
                    if(input.Length!=entry.Size)throw new InvalidDataException("Original driver file changed.");
                    long total=0;
                    while(total<entry.Size){
                        int count=input.Read(buffer,0,(int)Math.Min(buffer.Length,entry.Size-total));
                        if(count==0)throw new EndOfStreamException();
                        sha.TransformBlock(buffer,0,count,buffer,0);output.Write(buffer,0,count);total+=count;
                    }
                    if(input.ReadByte()!=-1)throw new InvalidDataException("Original driver file grew.");
                    sha.TransformFinalBlock(buffer,0,0);entry.Hash=Hex(sha.Hash);output.Flush(true);
                }
            }
            var after=Inventory(source,false);
            if(after.Length!=entries.Length||after.Where((entry,index)=>entry.Relative!=entries[index].Relative||entry.Size!=entries[index].Size).Any())
                throw new InvalidDataException("Original driver package changed during backup.");
            // The manifest is written last. Its digest is also pinned by the batch
            // completion record, so partial backup directories cannot be restored.
            var lines=new[]{"WSM-DRIVER-BACKUP-1",DriverTicket.Key(candidate),Encode(name)}
                .Concat(entries.Select(e=>e.Hash+" "+e.Size.ToString(CultureInfo.InvariantCulture)+" "+Encode(e.Relative)));
            byte[] manifest=Utf8.GetBytes(String.Join("\n",lines)+"\n");
            if(manifest.Length>ManifestLimit)throw new InvalidDataException("Driver backup manifest too large.");
            WriteDurable(Path.Combine(item,"manifest.txt"),manifest,protect);
            string digest=Hash(manifest);
            VerifySnapshot(item,candidate,digest,protect);
            return digest;
        }

        internal static string VerifySnapshot(string item,DriverCandidate candidate,string digest,bool protect){
            RegularDirectories(item);
            if(protect)VerifyProtection(item,true);
            byte[] manifest=ReadBounded(Path.Combine(item,"manifest.txt"),ManifestLimit,protect);
            if(!IsHash(digest)||Hash(manifest)!=digest)throw new InvalidDataException("Driver backup manifest changed.");
            string[] lines=Utf8.GetString(manifest).Split('\n');
            if(lines.Length<5||lines.Length>FileLimit+4||lines[0]!="WSM-DRIVER-BACKUP-1"||
                lines[1]!=DriverTicket.Key(candidate)||lines[lines.Length-1]!="")throw new InvalidDataException("Wrong driver backup.");
            string inf=Decode(lines[2]);
            if(Path.GetFileName(inf)!=inf||!inf.EndsWith(".inf",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Invalid backup INF.");
            string payload=Path.Combine(item,"payload");
            var files=Inventory(payload,protect);
            if(files.Length!=lines.Length-4)throw new InvalidDataException("Driver backup file list changed.");
            for(int i=0;i<files.Length;i++){
                var fields=lines[i+3].Split(' ');
                long size;
                if(fields.Length!=3||!IsHash(fields[0])||!Int64.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out size)||
                    size!=files[i].Size||fields[1]!=size.ToString(CultureInfo.InvariantCulture)||Decode(fields[2])!=files[i].Relative||
                    Digest(Full(payload,files[i].Relative),true)!=fields[0])throw new InvalidDataException("Driver backup content changed.");
            }
            string path=Full(payload,inf);
            if(!files.Any(e=>e.Relative==inf)||!Eq(Digest(path,true),candidate.CurrentHash))throw new InvalidDataException("Original backup INF differs.");
            return path;
        }

        private static string BatchPath(Guid batchId){
            if(batchId==Guid.Empty)throw new ArgumentException("Invalid driver backup ID.");
            return Path.Combine(RootPath,batchId.ToString("N"));
        }
        internal static void CheckCleanupTree(string directory){
            RegularDirectories(directory);VerifyProtection(directory,true);
            foreach(string path in Directory.EnumerateFileSystemEntries(directory)){
                var attributes=File.GetAttributes(path);
                if((attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Unsafe incomplete backup directory.");
                if((attributes&FileAttributes.Directory)!=0)CheckCleanupTree(path);
                else VerifyProtection(path,false);
            }
        }
        internal static void Create(Guid batchId,DriverCandidate[] plan){
            if(plan==null||plan.Length<1||plan.Length>DriverBatch.Limit||
                !DriverBatch.Valid(String.Join(",",plan.Select(DriverTicket.Key)))||
                plan.Select(c=>c.Instance).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=plan.Length)
                throw new ArgumentException("Invalid driver backup plan.");
            string batch=BatchPath(batchId);
            TrustedParent(Path.GetDirectoryName(RootPath));
            NewDirectory(RootPath,true,true);
            var sources=plan.Select(StoredInf).ToArray();
            var sizes=sources.Select(p=>Inventory(Path.GetDirectoryName(p),false).Sum(e=>e.Size)).ToArray();
            long bytes=sizes.Sum();
            if(bytes>BatchLimit||new DriveInfo(Path.GetPathRoot(batch)).AvailableFreeSpace<checked(bytes+Reserve))
                throw new IOException("Insufficient disk space for all original driver packages.");
            NewDirectory(batch,true);
            try{
                var records=new List<string>();
                for(int i=0;i<plan.Length;i++){
                    var c=plan[i];
                    // Re-resolve the original in case Windows serviced it during the backup.
                    if(!Eq(StoredInf(c),sources[i]))throw new InvalidDataException("Original package location changed.");
                    string key=DriverTicket.Key(c),item=Path.Combine(batch,key);
                    NewDirectory(item,true);
                    var manifest=SnapshotPackage(sources[i],item,c,true,sizes[i]);
                    string inf=Path.Combine(item,"payload",Path.GetFileName(sources[i]));
                    // Third-party packages must be independently signed in the copied tree.
                    // Inbox packages may rely on a Windows system catalog instead.
                    if(Regex.IsMatch(c.CurrentInf,@"\Aoem[0-9]+\.inf\z",RegexOptions.IgnoreCase)&&
                        !VendorSignature.InfMatches(inf,DriverTicket.ClassName(c.ClassGuid)))
                        throw new InvalidDataException("Copied original driver catalog is not valid.");
                    records.Add(key+" "+manifest);
                }
                WriteDurable(Path.Combine(batch,"complete.txt"),Utf8.GetBytes(String.Join("\n",records)+"\n"),true);
            }catch(Exception error){
                try{
                    if(!Eq(Path.GetDirectoryName(Path.GetFullPath(batch)),RootPath)||!Eq(batch,BatchPath(batchId)))
                        throw new InvalidDataException("Unexpected backup cleanup path.");
                    TrustedParent(Path.GetDirectoryName(RootPath));VerifyProtection(RootPath,true);
                    CheckCleanupTree(batch);
                    Directory.Delete(batch,true);
                }catch(Exception){
                    throw new IOException(error.Message+" Incomplete backup preserved: "+batch,error);
                }
                throw;
            }
        }
        private static string VerifiedInf(Guid batchId,DriverCandidate candidate){
            string batch=BatchPath(batchId);
            TrustedParent(Path.GetDirectoryName(RootPath));
            RegularDirectories(batch);VerifyProtection(RootPath,true);VerifyProtection(batch,true);
            string[] records=Utf8.GetString(ReadBounded(Path.Combine(batch,"complete.txt"),DriverBatch.Limit*130,true)).Split('\n');
            if(records.Length<2||records.Length>DriverBatch.Limit+1||records[records.Length-1]!="")
                throw new InvalidDataException("Incomplete driver backup.");
            var entries=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(string row in records.Take(records.Length-1)){
                string[] fields=row.Split(' ');
                if(fields.Length!=2||!IsHash(fields[0])||!IsHash(fields[1])||entries.ContainsKey(fields[0]))
                    throw new InvalidDataException("Invalid driver backup completion record.");
                entries.Add(fields[0],fields[1]);
            }
            string key=DriverTicket.Key(candidate);
            if(!entries.ContainsKey(key))throw new InvalidDataException("Device not present in completed driver backup.");
            return VerifySnapshot(Path.Combine(batch,key),candidate,entries[key],true);
        }
        internal static void Verify(Guid batchId,DriverCandidate candidate){VerifiedInf(batchId,candidate);}
        internal static string PathFor(Guid batchId,DriverCandidate candidate){
            string inf=VerifiedInf(batchId,candidate);
            if(!VendorSignature.InfMatches(inf,DriverTicket.ClassName(candidate.ClassGuid)))
                throw new InvalidDataException("Backup cannot be independently verified by Windows for staging; original inbox/system package recovery is required.");
            return inf;
        }
    }
}
