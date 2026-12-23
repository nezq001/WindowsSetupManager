using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using Wsm;

internal static class VendorStageTests
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool CreateHardLinkW(string link,string original,IntPtr reserved);
    private static readonly UTF8Encoding Utf8=new UTF8Encoding(false);
    private static string Hash(byte[] bytes)
    {
        using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
    }
    private static string Base64(string value){return Convert.ToBase64String(Utf8.GetBytes(value));}
    private static string Header(string path)
    {
        return "WSM-VENDOR-1\nNVIDIA\n"+Base64(@"PCI\VEN_10DE&DEV_1234\TEST") +"\n"+Base64(path)+"\n";
    }
    private static string Row(string path,byte[] content)
    {
        return Hash(content)+" "+content.Length.ToString(CultureInfo.InvariantCulture)+" "+Base64(path)+"\n";
    }
    private static void Reject(Action test,string what)
    {
        try {test();}catch(InvalidDataException){return;}
        throw new InvalidOperationException("Accepted "+what);
    }
    internal static void Run()
    {
        string dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"wsm-stage-test-"+Guid.NewGuid().ToString("N"))).FullName;
        try{
            var inf=Utf8.GetBytes("fake test INF; never sent to PnPUtil");
            byte[] other=Utf8.GetBytes("fixture bytes");
            string source=Directory.CreateDirectory(Path.Combine(dir,"source")).FullName;
            string payload=Directory.CreateDirectory(Path.Combine(source,"payload")).FullName;
            string work=Directory.CreateDirectory(Path.Combine(dir,"work")).FullName;
            string relative="driver.inf";
            byte[] manifest=Utf8.GetBytes(Header(relative)+Row(relative,inf)+Row("nested/file.dat",other));
            string ticket=Hash(manifest);
            Directory.CreateDirectory(Path.Combine(payload,"nested"));
            File.WriteAllBytes(Path.Combine(source,"manifest.txt"),manifest);
            File.WriteAllBytes(Path.Combine(payload,relative),inf);
            File.WriteAllBytes(Path.Combine(payload,"nested","file.dat"),other);
            File.WriteAllText(Path.Combine(payload,"unlisted.txt"),"must not enter the snapshot");
            var request=VendorStage.VerifySnapshot(source,work,ticket);
            string snapshot=Path.Combine(work,"payload");
            if(request.Inf!=relative||request.Files.Length!=2||!File.ReadAllBytes(Path.Combine(snapshot,relative)).SequenceEqual(inf)||
                !File.ReadAllBytes(Path.Combine(snapshot,"nested","file.dat")).SequenceEqual(other)||File.Exists(Path.Combine(snapshot,"unlisted.txt")))
                throw new InvalidDataException("Prepared package snapshot mismatch.");
            // A modified file after preview must fail independently of the signed INF checks.
            File.WriteAllBytes(Path.Combine(payload,relative),other);
            string changed=Directory.CreateDirectory(Path.Combine(dir,"changed")).FullName;
            Reject(()=>VendorStage.VerifySnapshot(source,changed,ticket),"changed file length");
            var replacement=(byte[])inf.Clone();replacement[0]^=0x11;
            File.WriteAllBytes(Path.Combine(payload,relative),replacement);
            string tampered=Directory.CreateDirectory(Path.Combine(dir,"tampered")).FullName;
            Reject(()=>VendorStage.VerifySnapshot(source,tampered,ticket),"same-length changed file");
            // A source file that resolves through hard links is not an ordinary
            // package snapshot, even if its contents happen to match the ticket.
            File.Delete(Path.Combine(payload,relative));
            string linked=Path.Combine(dir,"linked.dat");
            File.WriteAllBytes(linked,inf);
            if(!CreateHardLinkW(Path.Combine(payload,relative),linked,IntPtr.Zero))
                throw new InvalidOperationException("Test hard link could not be created.");
            string linkedWork=Directory.CreateDirectory(Path.Combine(dir,"linked-work")).FullName;
            Reject(()=>VendorStage.VerifySnapshot(source,linkedWork,ticket),"linked source file");
            Reject(()=>VendorStage.Parse(manifest,new string('0',64)),"changed manifest");
            foreach(string path in new[]{"../escape.inf","x/../y.inf","nested\\file.inf","C:/driver.inf","/driver.inf",
                "x/CON.dat","AUX","file.inf:stream","dir./driver.inf","dir /driver.inf","dir//driver.inf"})
                Reject(()=>VendorStage.RelativePath(path),"unsafe path "+path);
            byte[] duplicate=Utf8.GetBytes(Header(relative)+Row(relative,inf)+Row("DRIVER.INF",inf));
            Reject(()=>VendorStage.Parse(duplicate,Hash(duplicate)),"case-fold duplicate");
            byte[] wrongVendor=Utf8.GetBytes((Header(relative)+Row(relative,inf)).Replace("NVIDIA","AMD"));
            Reject(()=>VendorStage.Parse(wrongVendor,Hash(wrongVendor)),"mismatched PCI vendor");
            byte[] absent=Utf8.GetBytes(Header(relative)+Row("absent.inf",inf));
            Reject(()=>VendorStage.Parse(absent,Hash(absent)),"missing selected INF");
            if(VendorStage.ValidTicket(ticket+" ")||VendorStage.ValidTicket(ticket.ToUpperInvariant())||VendorStage.ValidTicket("not-a-ticket"))
                throw new InvalidDataException("Invalid stage ticket accepted.");
            Console.WriteLine("PASS vendor staging: immutable snapshot, source file hashes, manifest and file binding, rejected unsafe path, duplicate, vendor mismatch and absent INF.");
        }finally{Directory.Delete(dir,true);}
    }
}
