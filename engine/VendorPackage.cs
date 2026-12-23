using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace Wsm
{
    public sealed class VendorInfCandidate
    {
        public readonly string RelativePath, Provider, Version, HardwareId, Hash;
        internal readonly string Source;

        internal VendorInfCandidate(string root,string file,string provider,string version,string id,string hash)
        {
            RelativePath=VendorPackage.Relative(root,file);
            Source=file;Provider=provider;Version=version;HardwareId=id;Hash=hash;
        }
    }

    public sealed class VendorInspection : IDisposable
    {
        public string Report { get; internal set; }
        public VendorInfCandidate[] Candidates { get; internal set; }
        internal VendorDevice Device;
        internal string Workspace;
        internal VendorInspection(string report)
        {
            Report=report;
            Candidates=new VendorInfCandidate[0];
        }
        public void Dispose()
        {
            if(Workspace==null)return;
            VendorPackage.CleanupWorkspace(Workspace);
            Workspace=null;
        }
    }

    // Preparation is an ordinary-user operation. The broker independently verifies
    // the request and its copied payload before asking Windows to stage a package.
    internal static class VendorPackage
    {
        private const int MaxFiles=12000;
        private const long MaxPayload=4L*1024*1024*1024,MaxExe=3L*1024*1024*1024;
        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);

        internal static bool SupportsExtraction(VendorDevice device)
        {
            return device!=null && (device.Vendor=="NVIDIA"||device.Vendor=="AMD")&&
                String.Equals(device.Class,"Display",StringComparison.OrdinalIgnoreCase);
        }

        private static VendorDevice Current(VendorDevice selection)
        {
            var device=VendorDrivers.Devices().SingleOrDefault(d=>String.Equals(d.Instance,selection.Instance,StringComparison.OrdinalIgnoreCase));
            if(!SupportsExtraction(device)||device.Vendor!=selection.Vendor)
                throw new InvalidOperationException("Selected display device no longer matches the package request.");
            return device;
        }

        internal static VendorInspection Inspect(VendorDevice selection,string path,bool en,bool makeSnapshot)
        {
            if(!SupportsExtraction(selection))throw new InvalidOperationException("Vendor archive extraction is unavailable for this device.");
            using(var identity=WindowsIdentity.GetCurrent())
                if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException(en?"Open WSM without administrator rights to extract driver archives.":"Для извлечения архива откройте WSM без прав администратора.");
            var device=Current(selection);
            string root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"WSM-vendor-"+Guid.NewGuid().ToString("N"))).FullName;
            string archive=makeSnapshot?Path.Combine(root,"package.exe"):path;
            string extracted=Directory.CreateDirectory(Path.Combine(root,"extracted")).FullName;
            try {
                if(makeSnapshot)CopyFile(path,archive,MaxExe);
                EnsureOrdinary(archive);
                string publisher,hash;
                // Deny other writers until signature checking and extraction both finish.
                using(var locked=new FileStream(archive,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    if(locked.Length>MaxExe)throw new InvalidDataException("Driver archive exceeds size limits.");
                    publisher=VendorSignature.Publisher(archive,device.Vendor);
                    hash=Sha(locked);
                    VendorArchive.Extract(archive,extracted);
                }
                var candidates=FindCandidates(device,extracted);
                if(candidates.Length==0)throw new InvalidDataException(en?
                    "The archive contains no catalog-signed Display INF matching this GPU on this Windows version.":
                    "В архиве нет Display INF с проверенной подписью каталога для этого GPU и версии Windows.");
                if(makeSnapshot)File.Delete(archive);
                return new VendorInspection(publisher+Environment.NewLine+"SHA256: "+hash+Environment.NewLine+
                    (en?"Archive extracted without running setup. Compatible signed INF files: ":"Архив извлечён без запуска установщика. Совместимые подписанные INF: ")+candidates.Length)
                    {Device=device,Workspace=root,Candidates=candidates};
            } catch { CleanupWorkspace(root);throw; }
        }

        internal static VendorInfCandidate[] FindCandidates(VendorDevice device,string root)
        {
            if(!SupportsExtraction(device))return new VendorInfCandidate[0];
            var candidates=new List<VendorInfCandidate>();
            int files=0;long size=0;
            foreach(string file in Files(root)){
                if(++files>30000||(size=checked(size+new FileInfo(file).Length))>12L*1024*1024*1024)
                    throw new InvalidDataException("Extracted archive exceeds limits.");
                if(!String.Equals(Path.GetExtension(file),".inf",StringComparison.OrdinalIgnoreCase))continue;
                string hardwareId;
                try{hardwareId=InfModels.MatchingId(file,device.HardwareIds);}
                catch(Win32Exception){continue;}
                if(hardwareId==null||!VendorSignature.DisplayInfMatches(file,device.Vendor))continue;
                string version=InfModels.VersionField(file,"DriverVer",2);
                if(String.IsNullOrWhiteSpace(version))version="";
                candidates.Add(new VendorInfCandidate(root,file,InfModels.VersionField(file,"Provider",1),version,hardwareId,Sha(file)));
            }
            return candidates.OrderBy(c=>c.RelativePath,StringComparer.Ordinal).ToArray();
        }

        // Copy the selected INF directory, including sibling catalogs and referenced
        // subdirectories, instead of staging every INF in the vendor installer.
        internal static string Prepare(VendorInspection inspection,VendorInfCandidate candidate)
        {
            if(inspection==null||inspection.Workspace==null||!inspection.Candidates.Contains(candidate))
                throw new InvalidOperationException("Preview the package again.");
            VendorDevice device=Current(inspection.Device);
            if(!String.Equals(Sha(candidate.Source),candidate.Hash,StringComparison.OrdinalIgnoreCase)||
                !VendorSignature.DisplayInfMatches(candidate.Source,device.Vendor)||
                InfModels.MatchingId(candidate.Source,device.HardwareIds)==null)
                throw new InvalidDataException("The selected INF or device changed. Preview the package again.");
            string sourceRoot=Path.GetDirectoryName(candidate.Source);
            string requestFolder="driver-"+Guid.NewGuid().ToString("N");
            var entries=new SortedDictionary<string,PreparedFile>(StringComparer.Ordinal);
            long size=0;
            foreach(string source in Files(sourceRoot)){
                if(entries.Count>=MaxFiles)throw new InvalidDataException("Driver package contains too many files.");
                string relative=requestFolder+"/"+Relative(sourceRoot,source);
                if(relative.Length>512)throw new InvalidDataException("Driver file path exceeds limits.");
                using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    size=checked(size+input.Length);
                    if(size>MaxPayload)throw new InvalidDataException("Driver package exceeds size limits.");
                    entries.Add(relative,new PreparedFile{Source=source,Size=input.Length,Hash=Sha(input)});
                }
            }
            string infRelative=requestFolder+"/"+Path.GetFileName(candidate.Source);
            if(entries[infRelative].Hash!=candidate.Hash)throw new InvalidDataException("The selected INF changed during preparation.");
            string manifest="WSM-VENDOR-1\n"+device.Vendor+"\n"+B64(device.Instance)+"\n"+B64(infRelative)+"\n"+
                String.Join("\n",entries.Select(entry=>entry.Value.Hash+" "+entry.Value.Size.ToString(CultureInfo.InvariantCulture)+" "+B64(entry.Key)))+"\n";
            byte[] bytes=Utf8.GetBytes(manifest);
            if(bytes.Length>8*1024*1024)throw new InvalidDataException("Driver manifest exceeds limits.");
            string ticket;
            using(var stream=new MemoryStream(bytes,false))ticket=Sha(stream);
            string work=Path.Combine(RequestRoot(),ticket);
            if(Directory.Exists(work))throw new IOException("Driver request already exists.");
            Directory.CreateDirectory(work);
            try {
                string payload=Directory.CreateDirectory(Path.Combine(work,"payload")).FullName;
                foreach(var entry in entries){
                    string target=Path.Combine(payload,entry.Key.Replace('/',Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    var record=entry.Value;
                    if(CopyFile(record.Source,target,record.Size)!=record.Size||Sha(target)!=record.Hash)
                        throw new InvalidDataException("Driver package changed during preparation.");
                }
                string inf=Path.Combine(payload,infRelative.Replace('/',Path.DirectorySeparatorChar));
                if(!String.Equals(Sha(inf),candidate.Hash,StringComparison.OrdinalIgnoreCase)||
                    !VendorSignature.DisplayInfMatches(inf,device.Vendor)||
                    InfModels.MatchingId(inf,device.HardwareIds)==null)
                    throw new InvalidDataException("Copied driver package failed verification.");
                // Publish the manifest only after the entire payload is copied and
                // verified. Windows may keep catalog or scanner handles open, which
                // makes renaming the full directory unreliable.
                string pending=Path.Combine(work,"manifest.partial");
                File.WriteAllBytes(pending,bytes);
                File.Move(pending,Path.Combine(work,"manifest.txt"));
                return ticket;
            }catch{CleanupWorkspace(work);throw;}
        }

        private sealed class PreparedFile
        {
            internal string Source,Hash;
            internal long Size;
        }

        private static string RequestRoot()
        {
            string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WindowsSetupManager","VendorPrepared");
            Directory.CreateDirectory(root);
            EnsureOrdinary(root);
            EnsureOrdinary(Path.GetDirectoryName(root));
            return root;
        }

        internal static void RemoveRequest(string ticket)
        {
            if(ticket==null||!Regex.IsMatch(ticket,@"\A[0-9a-f]{64}\z"))throw new ArgumentException("Invalid request ticket.");
            CleanupWorkspace(Path.Combine(RequestRoot(),ticket));
        }

        internal static string Relative(string root,string file)
        {
            root=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            string full=Path.GetFullPath(file);
            if(!full.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Path leaves package.");
            string relative=full.Substring(root.Length).Replace(Path.DirectorySeparatorChar,'/');
            if(relative.Length==0||relative.Length>512)throw new InvalidDataException("Driver file path exceeds limits.");
            foreach(string part in relative.Split('/')){
                if(String.IsNullOrWhiteSpace(part)||part=="."||part==".."||part.EndsWith(".")||part.EndsWith(" ")||
                    part.IndexOfAny(Path.GetInvalidFileNameChars())>=0||Regex.IsMatch(part,@"\A(?:CON|NUL|PRN|AUX|COM[0-9]|LPT[0-9])(?:\.|\z)",RegexOptions.IgnoreCase))
                    throw new InvalidDataException("Unsafe package path.");
            }
            return relative;
        }

        private static IEnumerable<string> Files(string root)
        {
            EnsureOrdinary(root);
            foreach(string file in Directory.EnumerateFiles(root)){
                EnsureOrdinary(file);
                yield return file;
            }
            foreach(string directory in Directory.EnumerateDirectories(root)){
                EnsureOrdinary(directory);
                foreach(string file in Files(directory))yield return file;
            }
        }

        private static void EnsureOrdinary(string path)
        {
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Package reparse point refused.");
        }

        internal static void RemoveWorkspace(string root)
        {
            if(!Directory.Exists(root))return;
            EnsureOrdinary(root);
            // Workspaces are created by WSM. Do not recursively clean a tree
            // which was replaced with reparse points.
            foreach(string ignored in Files(root)){}
            Directory.Delete(root,true);
        }

        internal static void CleanupWorkspace(string root)
        {
            try{RemoveWorkspace(root);}
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            catch(InvalidDataException){}
        }

        private static long CopyFile(string source,string target,long limit)
        {
            EnsureOrdinary(source);
            using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                if(input.Length>limit)throw new InvalidDataException("Driver package exceeds size limits.");
                byte[] buffer=new byte[65536];int count;long total=0;
                while((count=input.Read(buffer,0,buffer.Length))>0){
                    total+=count;
                    if(total>limit)throw new InvalidDataException("Driver package exceeds size limits.");
                    output.Write(buffer,0,count);
                }
                return total;
            }
        }

        private static string B64(string value){return Convert.ToBase64String(Utf8.GetBytes(value));}
        private static string Sha(string file){using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))return Sha(stream);}
        private static string Sha(Stream stream){using(var algorithm=SHA256.Create())return BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
    }
}
