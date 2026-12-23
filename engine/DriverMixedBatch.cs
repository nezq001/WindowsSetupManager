using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Wsm
{
    internal sealed class MixedDriverEntry
    {
        internal string Kind,Instance,OriginalKey,Ticket,Hash;
    }

    // The normal UI publishes a bounded request identified by its digest. The broker
    // independently verifies every entry against Windows before staging or binding.
    internal static class DriverMixedBatch
    {
        internal const int MaxRequest=64*1024;
        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        private static bool Eq(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        internal static bool ValidTicket(string value){return value!=null&&Regex.IsMatch(value,@"\A[0-9a-f]{64}\z");}

        internal static bool ValidWua(string value){
            if(String.IsNullOrEmpty(value))return false;
            var fields=value.Split('.');Guid id;int revision;
            return fields.Length==2&&Guid.TryParseExact(fields[0],"D",out id)&&id!=Guid.Empty&&fields[0]==id.ToString("D")&&
                Int32.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out revision)&&revision>=0&&
                fields[1]==revision.ToString(CultureInfo.InvariantCulture);
        }

        private static bool ValidEntry(MixedDriverEntry item){
            return item!=null&&!String.IsNullOrWhiteSpace(item.Instance)&&item.Instance.Length<=512&&!item.Instance.Any(Char.IsControl)&&
                ValidTicket(item.OriginalKey)&&((item.Kind=="local"&&ValidTicket(item.Ticket)&&item.Hash=="-")||
                (item.Kind=="wua"&&ValidWua(item.Ticket)&&item.Hash=="-")||
                (item.Kind=="vendor"&&ValidTicket(item.Ticket)&&ValidTicket(item.Hash)));
        }

        private static void Validate(MixedDriverEntry[] entries){
            if(entries==null||entries.Length<1||entries.Length>DriverBatch.Limit||entries.Any(e=>!ValidEntry(e))||
                entries.Select(e=>e.Instance).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=entries.Length)
                throw new InvalidDataException("Invalid or conflicting driver update plan.");
        }

        private static string Digest(byte[] bytes){
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
        private static string Encode(string value){return Convert.ToBase64String(Utf8.GetBytes(value));}
        private static string Decode(string value){
            if(value.Length>4096)throw new InvalidDataException("Driver instance ID too long.");
            string result=Utf8.GetString(Convert.FromBase64String(value));
            if(Encode(result)!=value)throw new InvalidDataException("Noncanonical driver instance ID.");
            return result;
        }

        internal static byte[] Serialize(MixedDriverEntry[] entries,out string ticket){
            Validate(entries);
            byte[] bytes=Utf8.GetBytes("WSM-MIXED-1\n"+Guid.NewGuid().ToString("N")+"\n"+
                String.Join("\n",entries.Select(e=>e.Kind+" "+Encode(e.Instance)+" "+e.OriginalKey+" "+e.Ticket+" "+e.Hash))+"\n");
            if(bytes.Length>MaxRequest)throw new InvalidDataException("Driver update request too large.");
            ticket=Digest(bytes);return bytes;
        }

        internal static MixedDriverEntry[] Parse(byte[] bytes,string ticket){
            if(bytes==null||bytes.Length==0||bytes.Length>MaxRequest||!ValidTicket(ticket)||Digest(bytes)!=ticket)
                throw new InvalidDataException("Driver update request digest differs.");
            string[] lines=Utf8.GetString(bytes).Split('\n');Guid nonce;
            if(lines.Length<4||lines.Length>DriverBatch.Limit+3||lines[0]!="WSM-MIXED-1"||lines[lines.Length-1]!=""||
                !Guid.TryParseExact(lines[1],"N",out nonce)||nonce==Guid.Empty||lines[1]!=nonce.ToString("N"))
                throw new InvalidDataException("Invalid driver update manifest.");
            var entries=lines.Skip(2).Take(lines.Length-3).Select(line=>{
                var fields=line.Split(' ');
                if(fields.Length!=5)throw new InvalidDataException("Invalid driver update row.");
                return new MixedDriverEntry{Kind=fields[0],Instance=Decode(fields[1]),OriginalKey=fields[2],Ticket=fields[3],Hash=fields[4]};
            }).ToArray();
            Validate(entries);return entries;
        }

        private static string Root { get {return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WindowsSetupManager","DriverUpdateRequests");} }
        internal static string RequestPath(string ticket){
            if(!ValidTicket(ticket))throw new ArgumentException("Invalid driver update ticket.");
            return Path.Combine(Root,ticket+".txt");
        }
        private static void EnsureDirectories(string directory){
            for(string current=Path.GetFullPath(directory);current!=null;current=Path.GetDirectoryName(current)){
                var flags=File.GetAttributes(current);
                if((flags&FileAttributes.Directory)==0||(flags&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Unsafe driver request directory.");
                if(Eq(current,Path.GetPathRoot(current)))break;
            }
        }
        internal static string CreateRequest(MixedDriverEntry[] entries){
            string ticket;byte[] bytes=Serialize(entries,out ticket);
            Directory.CreateDirectory(Root);EnsureDirectories(Root);
            string final=RequestPath(ticket),temporary=Path.Combine(Root,Guid.NewGuid().ToString("N")+".partial");
            try {
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                }
                File.Move(temporary,final);return ticket;
            }finally{File.Delete(temporary);}
        }
        internal static void RemoveRequest(string ticket){
            string path=RequestPath(ticket);
            EnsureDirectories(Root);File.Delete(path);
        }

        internal static bool Newer(string provider,string version,string originalProvider,string originalVersion){
            Version current,target;
            bool comparable=!String.IsNullOrWhiteSpace(provider)&&!String.IsNullOrWhiteSpace(originalProvider)&&
                (Eq(provider,originalProvider)||new[]{"NVIDIA","AMD","Intel","Realtek"}.Any(v=>
                    VendorSignature.ProviderAllowed(v,provider)&&VendorSignature.ProviderAllowed(v,originalProvider)));
            return comparable&&Version.TryParse(originalVersion,out current)&&Version.TryParse(version,out target)&&target>current;
        }

        // Allow only the exact published INF and digest returned by Windows, the
        // original selected fingerprint, and a comparable newer version.
        internal static DriverCandidate ResolvePrepared(MixedDriverEntry entry,string inf,string hash,DriverCandidate[] available){
            if(entry.Kind=="vendor"&&!Eq(entry.Hash,hash))throw new InvalidDataException("Selected vendor INF digest changed.");
            var match=available.Where(c=>Eq(c.Instance,entry.Instance)&&Eq(c.Inf,inf)&&Eq(c.Hash,hash)&&
                DriverTicket.OriginalKey(c)==entry.OriginalKey&&Newer(c.Provider,c.Version,c.CurrentProvider,c.CurrentVersion)).ToArray();
            if(match.Length!=1)throw new InvalidOperationException("The downloaded driver is not a unique, signed, compatible newer node with a recoverable original. Refresh the search or verify it manually.");
            return match[0];
        }

        // All preparation and final resolution must succeed before any backup/binding
        // callback can run. Broker supplies only operations with pinned source identities.
        internal static int Execute(MixedDriverEntry[] entries,Action<MixedDriverEntry> validate,
            Func<MixedDriverEntry,DriverCandidate> prepare,Func<DriverCandidate[],int> install){
            Validate(entries);
            foreach(var item in entries)validate(item);
            var plan=entries.Select(prepare).ToArray();
            if(plan.Where((c,i)=>{
                var item=entries[i];
                return c==null||!Eq(c.Instance,item.Instance)||DriverTicket.OriginalKey(c)!=item.OriginalKey||
                    (item.Kind=="local"&&DriverTicket.Key(c)!=item.Ticket)||
                    (item.Kind!="local"&&!Newer(c.Provider,c.Version,c.CurrentProvider,c.CurrentVersion))||
                    (item.Kind=="vendor"&&!Eq(c.Hash,item.Hash));
            }).Any())
                throw new InvalidOperationException("Prepared driver selection differs from the approved plan.");
            return install(plan);
        }
    }
}
