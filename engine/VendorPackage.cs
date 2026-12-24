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
            return device!=null && VendorSignature.DeviceAllowed(device.Vendor,device.Class,device.Instance,device.HardwareIds,device.CompatibleIds);
        }

        private static VendorDevice Current(VendorDevice selection)
        {
            var device=VendorDrivers.Devices().SingleOrDefault(d=>String.Equals(d.Instance,selection.Instance,StringComparison.OrdinalIgnoreCase));
            if(!SupportsExtraction(device)||device.Vendor!=selection.Vendor||
                !String.Equals(device.Class,selection.Class,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Selected device no longer matches the package request.");
            return device;
        }

        internal static VendorInspection Inspect(VendorDevice selection,string path,bool en,bool makeSnapshot)
        { return Inspect(selection,path,Path.GetExtension(path),en,makeSnapshot); }

        internal static VendorInspection Inspect(VendorDevice selection,string path,string extension,bool en,bool makeSnapshot)
        {
            if(!SupportsExtraction(selection))throw new InvalidOperationException("Vendor archive extraction is unavailable for this device.");
            bool executable=String.Equals(extension,".exe",StringComparison.OrdinalIgnoreCase);
            bool cabinet=String.Equals(extension,".cab",StringComparison.OrdinalIgnoreCase);
            if(!executable&&!cabinet&&!String.Equals(extension,".zip",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ZIP, CAB or EXE required.");
            using(var identity=WindowsIdentity.GetCurrent())
                if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException(en?"Open Winluma without administrator rights to extract driver archives.":"Для извлечения архива откройте Winluma без прав администратора.");
            var device=Current(selection);
            string root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"WSM-vendor-"+Guid.NewGuid().ToString("N"))).FullName;
            string archive=makeSnapshot?Path.Combine(root,"package"+extension.ToLowerInvariant()):path;
            string extracted=Directory.CreateDirectory(Path.Combine(root,"extracted")).FullName;
            try {
                if(makeSnapshot)CopyFile(path,archive,MaxExe);
                EnsureOrdinary(archive);
                string publisher,hash;
                // Deny other writers until verification and extraction both finish.
                using(var locked=new FileStream(archive,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    if(locked.Length>MaxExe)throw new InvalidDataException("Driver archive exceeds size limits.");
                    publisher=executable?VendorSignature.Publisher(archive,device.Vendor):
                        (en?"Archive package; matching INF catalog signatures are verified separately.":"Архивный пакет; отдельно проверяются подписи каталогов подходящих INF.");
                    hash=Sha(locked);
                    if(executable)VendorArchive.Extract(archive,extracted);
                    else if(cabinet)Cabinet.Extract(archive,extracted);
                    else VendorDrivers.ExtractZip(archive,extracted);
                }
                var candidates=FindCandidates(device,extracted);
                if(candidates.Length==0&&!executable&&!cabinet)candidates=InspectNestedArchive(device,extracted);
                if(candidates.Length==0)throw new InvalidDataException(en?
                    "The archive contains no catalog-signed INF matching this device, class and Windows version.":
                    "В архиве нет INF с проверенной подписью каталога для этого устройства, класса и версии Windows.");
                if(makeSnapshot)File.Delete(archive);
                return new VendorInspection(publisher+Environment.NewLine+"SHA256: "+hash+Environment.NewLine+
                    (en?"Archive extracted without running setup. Compatible signed INF files: ":"Архив извлечён без запуска установщика. Совместимые подписанные INF: ")+candidates.Length)
                    {Device=device,Workspace=root,Candidates=candidates};
            } catch { CleanupWorkspace(root);throw; }
        }

        internal static VendorInspection InspectFolder(VendorDevice selection,string path,bool en)
        {
            if(!SupportsExtraction(selection))throw new InvalidOperationException("Vendor folder inspection is unavailable for this device.");
            using(var identity=WindowsIdentity.GetCurrent())
                if(new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException(en?"Open Winluma without administrator rights to inspect driver packages.":"Для проверки пакетов откройте Winluma без прав администратора.");
            var device=Current(selection);
            // The selected folder belongs to the user. Keep a separately owned
            // immutable snapshot and only clean that snapshot when preview ends.
            string root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"WSM-vendor-"+Guid.NewGuid().ToString("N"))).FullName;
            string snapshot=Directory.CreateDirectory(Path.Combine(root,"extracted")).FullName;
            try{
                int count=0;
                long total=0;
                foreach(string file in Files(path)){
                    if(++count>30000)throw new InvalidDataException("Driver folder file count limit.");
                    string target=Path.Combine(snapshot,Relative(path,file).Replace('/',Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    total=checked(total+CopyFile(file,target,12L*1024*1024*1024-total));
                }
                var candidates=FindCandidates(device,snapshot);
                if(candidates.Length==0)candidates=InspectNestedArchive(device,snapshot);
                if(candidates.Length==0)throw new InvalidDataException(en?"No catalog-signed matching INF in selected folder.":"В выбранной папке нет подходящего INF с проверенной подписью каталога.");
                return new VendorInspection((en?"Local folder snapshot. Compatible signed INF files: ":"Копия выбранной папки. Совместимые подписанные INF: ")+candidates.Length)
                    {Device=device,Workspace=root,Candidates=candidates};
            }catch{CleanupWorkspace(root);throw;}
        }

        // Official ZIP bundles can contain another ZIP or signed SFX. Only one
        // level is expanded, with fixed entry, size and archive count limits.
        private static VendorInfCandidate[] InspectNestedArchive(VendorDevice device,string root)
        {
            var archives=Files(root).Where(file=>String.Equals(Path.GetExtension(file),".zip",StringComparison.OrdinalIgnoreCase)).Take(5).ToArray();
            if(archives.Length>4)throw new InvalidDataException("Nested driver archive count limit.");
            var exes=Files(root).Where(file=>String.Equals(Path.GetExtension(file),".exe",StringComparison.OrdinalIgnoreCase)).Take(5).ToArray();
            foreach(string archive in archives){
                string destination=Directory.CreateDirectory(Path.Combine(root,"nested-"+Guid.NewGuid().ToString("N"))).FullName;
                VendorDrivers.ExtractZip(archive,destination);
                var found=FindCandidates(device,root);
                if(found.Length!=0)return found;
            }
            // Only an original, Authenticode-verified vendor SFX may be parsed by
            // the non-executing extractor. Ignore unrelated unsigned helper files.
            if(exes.Length>4)throw new InvalidDataException("Nested installer count limit.");
            foreach(string archive in exes){
                using(var locked=new FileStream(archive,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    try{VendorSignature.Publisher(archive,device.Vendor);}
                    catch(InvalidDataException){continue;}
                    string destination=Directory.CreateDirectory(Path.Combine(root,"nested-"+Guid.NewGuid().ToString("N"))).FullName;
                    VendorArchive.Extract(archive,destination);
                }
                var found=FindCandidates(device,root);
                if(found.Length!=0)return found;
            }
            return new VendorInfCandidate[0];
        }

        internal static VendorInfCandidate[] FindCandidates(VendorDevice device,string root)
        {
            if(device==null||!VendorSignature.ClassAllowed(device.Vendor,device.Class)||device.HardwareIds==null)
                return new VendorInfCandidate[0];
            if(String.Equals(device.Class,"System",StringComparison.OrdinalIgnoreCase)&&!SupportsExtraction(device))
                return new VendorInfCandidate[0];
            var approvedIds=device.HardwareIds.Where(id=>VendorSignature.HardwareVendorMatches(device.Vendor,id)).ToArray();
            if(approvedIds.Length==0)return new VendorInfCandidate[0];
            var candidates=new List<VendorInfCandidate>();
            int files=0;long size=0;
            foreach(string file in Files(root)){
                if(++files>30000||(size=checked(size+new FileInfo(file).Length))>12L*1024*1024*1024)
                    throw new InvalidDataException("Extracted archive exceeds limits.");
                if(!String.Equals(Path.GetExtension(file),".inf",StringComparison.OrdinalIgnoreCase))continue;
                string hardwareId;
                try{hardwareId=InfModels.MatchingId(file,approvedIds);}
                catch(Win32Exception){continue;}
                if(hardwareId==null||!VendorSignature.VendorInfMatches(file,device.Vendor,device.Class))continue;
                string version=InfModels.VersionField(file,"DriverVer",2);
                if(String.IsNullOrWhiteSpace(version))version="";
                candidates.Add(new VendorInfCandidate(root,file,InfModels.VersionField(file,"Provider",1),version,hardwareId,Sha(file)));
            }
            return candidates.OrderBy(c=>c.RelativePath,StringComparer.Ordinal).ToArray();
        }

        // Automatic preparation accepts only a comparable newer version for the
        // same device. Prefer the most specific matching hardware ID before version.
        // An equally ranked but different INF must be selected manually.
        internal static VendorInfCandidate SelectUpdate(VendorInspection inspection,DriverCandidate original)
        {
            if(inspection==null||original==null||!SupportsExtraction(inspection.Device)||
                !String.Equals(inspection.Device.Instance,original.Instance,StringComparison.OrdinalIgnoreCase)||
                !String.Equals(inspection.Device.Class,DriverTicket.ClassName(original.ClassGuid),StringComparison.OrdinalIgnoreCase)||
                original.ProblemCode!=0||String.IsNullOrWhiteSpace(original.CurrentInf))
                throw new InvalidOperationException("The original device does not match the verified vendor package.");
            var device=inspection.Device;
            var candidates=inspection.Candidates.Where(candidate=>candidate!=null&&
                VendorSignature.ProviderAllowed(device.Vendor,candidate.Provider)&&
                VendorSignature.HardwareVendorMatches(device.Vendor,candidate.HardwareId)&&
                DriverMixedBatch.Newer(candidate.Provider,candidate.Version,original.CurrentProvider,original.CurrentVersion))
                .Select(candidate=>new{Candidate=candidate,Version=Version.Parse(candidate.Version),
                    Rank=Array.FindIndex(device.HardwareIds,id=>String.Equals(id,candidate.HardwareId,StringComparison.OrdinalIgnoreCase))})
                .Where(candidate=>candidate.Rank>=0).OrderBy(candidate=>candidate.Rank).ThenByDescending(candidate=>candidate.Version).ToArray();
            if(candidates.Length==0)
                throw new InvalidOperationException("No compatible newer signed INF found. The driver may already be current; verify the package manually.");
            var best=candidates[0];
            if(candidates.Skip(1).Any(candidate=>candidate.Rank==best.Rank&&candidate.Version.Equals(best.Version)))
                throw new InvalidOperationException("Multiple compatible INF files have the same specificity and version. Select a package manually.");
            return best.Candidate;
        }

        // Copy the selected INF directory, including sibling catalogs and referenced
        // subdirectories, instead of staging every INF in the vendor installer.
        internal static string Prepare(VendorInspection inspection,VendorInfCandidate candidate)
        {
            if(inspection==null||inspection.Workspace==null||!inspection.Candidates.Contains(candidate))
                throw new InvalidOperationException("Preview the package again.");
            VendorDevice device=Current(inspection.Device);
            if(!String.Equals(Sha(candidate.Source),candidate.Hash,StringComparison.OrdinalIgnoreCase)||
                !VendorSignature.VendorInfMatches(candidate.Source,device.Vendor,device.Class)||
                InfModels.MatchingId(candidate.Source,device.HardwareIds.Where(id=>VendorSignature.HardwareVendorMatches(device.Vendor,id)).ToArray())==null)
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
            string manifest="WSM-VENDOR-2\n"+device.Vendor+"\n"+B64(device.Instance)+"\n"+B64(infRelative)+"\n"+B64(device.Class)+"\n"+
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
                    !VendorSignature.VendorInfMatches(inf,device.Vendor,device.Class)||
                    InfModels.MatchingId(inf,device.HardwareIds.Where(id=>VendorSignature.HardwareVendorMatches(device.Vendor,id)).ToArray())==null)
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
                    part.IndexOfAny(Path.GetInvalidFileNameChars())>=0||part.Any(Char.IsControl)||Regex.IsMatch(part,@"\A(?:CON|NUL|PRN|AUX|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|\z)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                    throw new InvalidDataException("Unsafe package path.");
            }
            return relative;
        }

        private static IEnumerable<string> Files(string root,bool bounded=true)
        {
            EnsureOrdinary(root);
            var folders=new Stack<string>();
            folders.Push(root);
            int visited=0;
            while(folders.Count!=0){
                string folder=folders.Pop();
                EnsureOrdinary(folder);
                foreach(string entry in Directory.EnumerateFileSystemEntries(folder)){
                    if(bounded&&++visited>30000)throw new InvalidDataException("Driver package entry count limit.");
                    var attributes=File.GetAttributes(entry);
                    if((attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Package reparse point refused.");
                    if((attributes&FileAttributes.Directory)!=0)folders.Push(entry);
                    else yield return entry;
                }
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
            // Workspaces are created by Winluma. Do not recursively clean a tree
            // which was replaced with reparse points.
            foreach(string ignored in Files(root,false)){}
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
