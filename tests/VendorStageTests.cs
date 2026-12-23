using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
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
    private static string Header2(string vendor,string instance,string cls,string path)
    {
        return "WSM-VENDOR-2\n"+vendor+"\n"+Base64(instance)+"\n"+Base64(path)+"\n"+Base64(cls)+"\n";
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
            if(!VendorStage.ReadBoundedRegular(Path.Combine(source,"manifest.txt"),manifest.Length).SequenceEqual(manifest)||
                VendorStage.CheckSelection(request,request.Instance.ToLowerInvariant(),Hash(inf).ToUpperInvariant())!=Hash(inf))
                throw new InvalidDataException("Prepared batch selection mismatch.");
            Reject(()=>VendorStage.ReadBoundedRegular(Path.Combine(source,"manifest.txt"),manifest.Length-1),"oversized batch manifest");
            Reject(()=>VendorStage.CheckSelection(request,@"PCI\VEN_10DE&DEV_1234\OTHER",Hash(inf)),"different device in batch");
            Reject(()=>VendorStage.CheckSelection(request,request.Instance,Hash(other)),"different INF in batch");
            Reject(()=>VendorStage.CheckSelection(request,request.Instance,null),"missing INF hash in batch");
            string snapshot=Path.Combine(work,"payload");
            if(request.Inf!=relative||request.Files.Length!=2||!File.ReadAllBytes(Path.Combine(snapshot,relative)).SequenceEqual(inf)||
                !File.ReadAllBytes(Path.Combine(snapshot,"nested","file.dat")).SequenceEqual(other)||File.Exists(Path.Combine(snapshot,"unlisted.txt")))
                throw new InvalidDataException("Prepared package snapshot mismatch.");
            if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
                Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted"&&
                new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)){
                string protectedWork=Path.Combine(dir,"protected-work");
                DriverBackup.NewDirectory(protectedWork,true);
                VendorStage.VerifySnapshot(source,protectedWork,ticket,true);
                DriverBackup.CheckCleanupTree(protectedWork);
                if(!File.ReadAllBytes(Path.Combine(protectedWork,"payload",relative)).SequenceEqual(inf))
                    throw new InvalidDataException("Protected vendor snapshot differs.");
                Console.WriteLine("PASS protected vendor snapshot: explicit administrator/SYSTEM owner and DACL on every item.");
            }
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
            Reject(()=>VendorStage.ReadBoundedRegular(linked,manifest.Length),"linked plan source");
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
            // Manifest v2 authorizes only vendor/class pairs. The broker rechecks
            // exact present HardwareID and chipset compatibility even with a valid digest.
            foreach(var accepted in new[]{
                new[]{"Intel",@"PCI\VEN_8086&DEV_1234\TEST","Net"},
                new[]{"Intel",@"PCI\VEN_8086&DEV_5678\TEST","Display"},
                new[]{"Intel",@"PCI\VEN_8086&DEV_1234\TEST","System"},
                new[]{"Realtek",@"PCI\VEN_10EC&DEV_8168\TEST","Net"},
                new[]{"Realtek",@"USB\VID_0BDA&PID_8153\TEST","Net"},
                new[]{"Realtek",@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0892\TEST","Media"},
                new[]{"Realtek",@"INTELAUDIO\FUNC_01&VEN_10EC&DEV_0256\TEST","Media"}}){
                byte[] data=Utf8.GetBytes(Header2(accepted[0],accepted[1],accepted[2],relative)+Row(relative,inf));
                var parsed=VendorStage.Parse(data,Hash(data));
                if(parsed.Vendor!=accepted[0]||parsed.Instance!=accepted[1]||parsed.Class!=accepted[2])
                    throw new InvalidDataException("Expanded manifest identity was lost.");
            }
            foreach(var rejected in new[]{
                new[]{"Intel",@"PCI\VEN_10EC&DEV_8168\TEST","Net"},
                new[]{"Intel",@"PCI\VEN_8086&DEV_1234\TEST","SCSIAdapter"},
                new[]{"Realtek",@"USB\VID_0BDA0&PID_8153\TEST","Net"},
                new[]{"Realtek",@"HDAUDIO\FUNC_01&VEN_8086&DEV_0256\TEST","Media"},
                new[]{"NVIDIA",@"PCI\VEN_10DE&DEV_1234\TEST","Net"},
                new[]{"AMD",@"PCI\VEN_1002&DEV_1234\TEST","Firmware"}}){
                byte[] data=Utf8.GetBytes(Header2(rejected[0],rejected[1],rejected[2],relative)+Row(relative,inf));
                Reject(()=>VendorStage.Parse(data,Hash(data)),"unsupported vendor/class/id");
            }
            string intelInstance=@"PCI\VEN_8086&DEV_1234\TEST";
            var intelIds=new[]{@"PCI\VEN_8086&DEV_1234"};
            if(!VendorSignature.DeviceAllowed("Intel","System",intelInstance,intelIds,new[]{@"PCI\CC_0C05"})||
                VendorSignature.DeviceAllowed("Intel","System",intelInstance,intelIds,new[]{@"PCI\CC_0106"})||
                VendorSignature.DeviceAllowed("Intel","System",intelInstance,intelIds,null)||
                VendorSignature.DeviceAllowed("Intel","Net",intelInstance,new[]{@"PCI\VEN_10EC&DEV_1234"},null))
                throw new InvalidDataException("Vendor device or chipset guard failed.");
            if(!VendorSignature.ProviderAllowed("Intel","Intel Corporation")||!VendorSignature.ProviderAllowed("Realtek","Realtek Semiconductor Corp.")||
                VendorSignature.ProviderAllowed("Intel","Realtek")||VendorSignature.ProviderAllowed("Realtek","Realtek Corporation impostor"))
                throw new InvalidDataException("Unexpected INF provider was accepted.");
            Console.WriteLine("PASS vendor manifest v2: Intel and Realtek identity/class matrix, USB/audio identities, legacy manifest, exact INF provider and restricted chipset guard.");
            Console.WriteLine("PASS vendor staging: immutable snapshot, source file hashes, batch device/INF binding, rejected unsafe path, duplicate, vendor mismatch and absent INF.");
        }finally{Directory.Delete(dir,true);}
    }
}
