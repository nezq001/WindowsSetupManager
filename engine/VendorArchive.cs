using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Wsm
{
    // Standalone 7-Zip is a parser, never a launcher for the supplied executable.
    // This class is intentionally absent from the privileged driver broker.
    internal static class VendorArchive
    {
        private const string ExtractorHash="DD3757F31C97E33776F2590317D4FB12F2DA075DB3DBB1E3F94D0F2A01D84FFA";
        private const long InputLimit=3L*1024*1024*1024, OutputLimit=12L*1024*1024*1024;
        private const int EntryLimit=30000, ListingLimit=16*1024*1024;
        [StructLayout(LayoutKind.Sequential)]
        private struct FileIdentity
        {
            internal uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
            internal uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileIdentity info);

        private sealed class Entry
        {
            internal string Name;
            internal bool Directory;
            internal long Size;
        }

        internal static void Extract(string file,string destination)
        {
            file=Path.GetFullPath(file);
            destination=Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar);
            if(!Directory.Exists(destination) || Directory.EnumerateFileSystemEntries(destination).Any())
                throw new InvalidDataException("Extraction requires an empty destination directory.");
            CheckOrdinaryPath(destination);
            CheckOrdinaryPath(file);
            string tool=Path.Combine(Path.GetDirectoryName(typeof(VendorArchive).Assembly.Location),"extractor","7za.exe");
            CheckOrdinaryPath(tool);
            using(var binary=new FileStream(tool,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                using(var sha=SHA256.Create())
                    if(!String.Equals(BitConverter.ToString(sha.ComputeHash(binary)).Replace("-",""),ExtractorHash,StringComparison.Ordinal))
                        throw new InvalidDataException("Bundled 7-Zip integrity check failed.");
                CheckPe(input);
                string listing=Run(tool,"l -slt -t7z -sccUTF-8 -bd -- "+Quote(file),60000,ListingLimit);
                var entries=Parse(listing,destination,input.Length);
                long required=entries.Values.Sum(x=>x.Size);
                var drive=new DriveInfo(Path.GetPathRoot(destination));
                if(drive.AvailableFreeSpace<required)throw new IOException("Insufficient space for driver archive.");
                Run(tool,"x -t7z -sccUTF-8 -bd -bb0 -y -aos -sns- "+Quote("-o"+destination)+" -- "+Quote(file),900000,1024*1024);
                VerifyTree(destination,entries);
            }
        }

        private static string Quote(string path)
        {
            if(path.IndexOf('"')>=0 || path.EndsWith("\\",StringComparison.Ordinal))
                throw new InvalidDataException("Unsupported extraction path.");
            return "\""+path+"\"";
        }

        private static void CheckOrdinaryPath(string path)
        {
            // The destination and all its parents must be normal filesystem entries.
            for(string item=path;!String.IsNullOrEmpty(item);item=Path.GetDirectoryName(item))
                if((File.GetAttributes(item)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Extraction does not follow reparse points.");
        }

        private static void CheckPe(FileStream input)
        {
            if(input.Length<64 || input.Length>InputLimit) throw new InvalidDataException("Unsupported vendor package size.");
            using(var reader=new BinaryReader(input,Encoding.UTF8,true))
            {
                if(reader.ReadUInt16()!=0x5A4D) throw new InvalidDataException("Expected a Windows executable archive.");
                input.Position=60;
                uint header=reader.ReadUInt32();
                if(header<64 || header>input.Length-4) throw new InvalidDataException("Invalid PE header.");
                input.Position=header;
                if(reader.ReadUInt32()!=0x00004550) throw new InvalidDataException("Invalid PE signature.");
            }
        }

        private static string ReadBounded(StreamReader reader,int limit)
        {
            var data=new StringBuilder();
            var buffer=new char[4096];
            int count;
            while((count=reader.Read(buffer,0,buffer.Length))>0)
            {
                if(data.Length>limit-count)throw new InvalidDataException("Archive parser output exceeded its limit.");
                data.Append(buffer,0,count);
            }
            return data.ToString();
        }

        private static string Run(string tool,string arguments,int timeout,int outputLimit)
        {
            var start=new ProcessStartInfo(tool,arguments) {
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory,
                RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true,
                StandardOutputEncoding=new UTF8Encoding(false,true),StandardErrorEncoding=new UTF8Encoding(false,true)
            };
            start.EnvironmentVariables["PATH"]=Environment.SystemDirectory;
            using(var process=Process.Start(start))
            {
                if(process==null)throw new IOException("Could not start archive parser.");
                process.StandardInput.Close();
                var stdout=Task.Run(()=>ReadBounded(process.StandardOutput,outputLimit));
                var stderr=Task.Run(()=>ReadBounded(process.StandardError,1024*1024));
                var clock=Stopwatch.StartNew();
                try
                {
                    while(!process.WaitForExit(100))
                    {
                        if(stdout.IsFaulted || stderr.IsFaulted)throw new InvalidDataException("Archive parser produced invalid or oversized output.");
                        if(clock.ElapsedMilliseconds>timeout)throw new TimeoutException("Archive parsing exceeded its time limit.");
                    }
                    if(!Task.WaitAll(new Task[]{stdout,stderr},5000))
                        throw new TimeoutException("Archive parser output did not close.");
                    if(process.ExitCode!=0 || stderr.Result.Trim().Length!=0)
                        throw new InvalidDataException("7-Zip refused this package (code "+process.ExitCode+").");
                    return stdout.Result;
                }
                finally
                {
                    if(!process.HasExited) {process.Kill();process.WaitForExit();}
                }
            }
        }

        private static Dictionary<string,Entry> Parse(string listing,string destination,long inputLength)
        {
            listing=listing.Replace("\r\n","\n").Replace("\r","\n");
            int split=listing.IndexOf("\n----------\n",StringComparison.Ordinal);
            if(split<0)throw new InvalidDataException("Archive has no readable 7z directory.");
            string header=listing.Substring(0,split);
            var type=Regex.Match(header,@"(?m)^Type = (.+)$");
            var offset=Regex.Match(header,@"(?m)^Offset = ([0-9]+)$");
            var size=Regex.Match(header,@"(?m)^Physical Size = ([0-9]+)$");
            long position,physical;
            if(!type.Success || type.Groups[1].Value!="7z" || !offset.Success || !size.Success ||
                !Int64.TryParse(offset.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out position) ||
                !Int64.TryParse(size.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out physical) ||
                position<=0 || physical<=0 || position>inputLength || physical>inputLength-position)
                throw new InvalidDataException("Expected a 7z archive inside a PE executable.");
            string records=listing.Substring(split+12);
            var result=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
            int entries=0;
            long total=0;
            foreach(string record in records.Split(new[]{"\n\n"},StringSplitOptions.RemoveEmptyEntries))
            {
                var lines=record.Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries);
                // A signed SFX can have a PE certificate table after the compressed data.
                if(lines.Length==1 && Regex.IsMatch(lines[0],@"^Warnings: [1-9][0-9]*$"))continue;
                var fields=new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(string line in lines)
                {
                    int equals=line.IndexOf(" = ",StringComparison.Ordinal);
                    if(equals<=0)throw new InvalidDataException("Unexpected archive metadata.");
                    string key=line.Substring(0,equals);
                    if(!new[]{"Path","Size","Packed Size","Modified","Created","Accessed","Attributes","CRC","Encrypted","Method","Block","Folder"}.Contains(key) ||
                        fields.ContainsKey(key))
                        throw new InvalidDataException("Unsupported archive entry metadata: "+key);
                    fields.Add(key,line.Substring(equals+3));
                }
                string name,amount,attributes,encrypted;
                long length;
                if(lines.Length==0 || !lines[0].StartsWith("Path = ",StringComparison.Ordinal) || !fields.TryGetValue("Path",out name) ||
                    !fields.TryGetValue("Size",out amount) || !Int64.TryParse(amount,NumberStyles.None,CultureInfo.InvariantCulture,out length) ||
                    !fields.TryGetValue("Attributes",out attributes) || !fields.TryGetValue("Encrypted",out encrypted) || encrypted!="-" ||
                    !Regex.IsMatch(attributes,@"^[ADHRSINCTO]*(?:_ [d-][rwxstST-]{9})?$") || attributes.Length==0)
                    throw new InvalidDataException("Encrypted, linked or malformed archive entry.");
                name=ValidateName(name,destination);
                bool directory=attributes.IndexOf('D')>=0 || attributes.Contains("_ d");
                string folder;
                if(fields.TryGetValue("Folder",out folder) && folder!=(directory?"+":"-"))
                    throw new InvalidDataException("Conflicting archive folder metadata.");
                if(directory && length!=0)throw new InvalidDataException("Invalid directory size.");
                if(++entries>EntryLimit || length>OutputLimit-total)throw new InvalidDataException("Archive exceeds extraction limits.");
                total+=length;
                Entry prior;
                if(result.TryGetValue(name,out prior))
                    throw new InvalidDataException("Duplicate archive path.");
                result.Add(name,new Entry{Name=name,Directory=directory,Size=length});
            }
            if(!result.Values.Any(entry=>!entry.Directory))throw new InvalidDataException("Archive is empty.");
            foreach(var entry in result.Values.ToArray())
            {
                for(string parent=Path.GetDirectoryName(entry.Name);!String.IsNullOrEmpty(parent);parent=Path.GetDirectoryName(parent))
                {
                    Entry value;
                    if(result.TryGetValue(parent,out value))
                    {
                        if(!value.Directory || !String.Equals(value.Name,parent,StringComparison.Ordinal))
                            throw new InvalidDataException("Conflicting archive paths.");
                    }
                    else {
                        if(result.Count>=EntryLimit)throw new InvalidDataException("Archive contains too many distinct paths.");
                        result.Add(parent,new Entry{Name=parent,Directory=true});
                    }
                }
            }
            return result;
        }

        private static string ValidateName(string name,string destination)
        {
            name=name.Replace('/','\\');
            foreach(string part in name.Split('\\'))
            {
                if(String.IsNullOrWhiteSpace(part) || part.Length>255 || part=="." || part==".." || part.EndsWith(".") || part.EndsWith(" ") ||
                    part.StartsWith(" ") || part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
                    part.Any(c=>Char.IsControl(c) || Char.GetUnicodeCategory(c)==UnicodeCategory.Format) ||
                    Regex.IsMatch(part,@"\A(?:CON|NUL|PRN|AUX|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|\z)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                    throw new InvalidDataException("Unsafe path in vendor archive.");
            }
            string path=Path.GetFullPath(Path.Combine(destination,name));
            if(path.Length>=260 || !path.StartsWith(destination+"\\",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Vendor archive path is outside destination or too long.");
            return name;
        }

        private static void VerifyTree(string destination,Dictionary<string,Entry> expected)
        {
            var folders=new Stack<string>();
            folders.Push(destination);
            while(folders.Count!=0)
            {
                foreach(string path in Directory.EnumerateFileSystemEntries(folders.Pop()))
                {
                    var attrs=File.GetAttributes(path);
                    if((attrs&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Extraction produced a reparse point.");
                    string relative=path.Substring(destination.Length+1);
                    Entry entry;
                    if(!expected.TryGetValue(relative,out entry))throw new InvalidDataException("Extraction produced an unexpected path.");
                    expected.Remove(relative);
                    bool folder=(attrs&FileAttributes.Directory)!=0;
                    if(folder!=entry.Directory)throw new InvalidDataException("Extracted entry type differs from archive metadata.");
                    if(folder)folders.Push(path);
                    else using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                    {
                        FileIdentity identity;
                        if(!GetFileInformationByHandle(stream.SafeFileHandle,out identity) || identity.Links!=1)
                            throw new InvalidDataException("Extraction produced a linked or unreadable file.");
                        if(stream.Length!=entry.Size)throw new InvalidDataException("Extracted file size differs from archive metadata.");
                    }
                    // User cleanup must be able to delete output even if the archive carried read-only attributes.
                    if((attrs&FileAttributes.ReadOnly)!=0)File.SetAttributes(path,attrs&~FileAttributes.ReadOnly);
                }
            }
            if(expected.Count!=0)throw new InvalidDataException("Archive extraction is incomplete.");
        }
    }
}
