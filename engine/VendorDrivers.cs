using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace Wsm
{
    public sealed class VendorDevice
    {
        public string Vendor, Name, Instance, Class, Page, Download, Sha512;
        public string[] HardwareIds;
    }

    public static class VendorDrivers
    {
        private const string IntelPage="https://www.intel.com/content/www/us/en/download/727998/intel-network-adapter-driver-for-microsoft-windows-11.html";
        private const string IntelZip="https://downloadmirror.intel.com/931390/Wired_driver_31.3_x64.zip";
        private const string IntelHash="3621b7dce617cb57b1e243bccf1defa5cacc8c9f1b8857c9ca1e71591eabe8bd64259cdadfdfe6041b7eca10c8324657a86592c4f758bb5d0af8c114bee24cd4";
        private const string NvidiaPage="https://www.nvidia.com/download/driverResults.aspx/288950/en-us/1000/";
        private static readonly string[] NvidiaModels={"RTX 5090","RTX 5080","RTX 5070 Ti","RTX 5070","RTX 5060 Ti","RTX 5060","RTX 5050","RTX 4090","RTX 4080 SUPER","RTX 4080","RTX 4070 Ti SUPER","RTX 4070 Ti","RTX 4070 SUPER","RTX 4070","RTX 4060 Ti","RTX 4060","RTX 3090 Ti","RTX 3090","RTX 3080 Ti","RTX 3080","RTX 3070 Ti","RTX 3070","RTX 3060 Ti","RTX 3060","RTX 3050","RTX 2080 Ti","RTX 2080 SUPER","RTX 2080","RTX 2070 SUPER","RTX 2070","RTX 2060 SUPER","RTX 2060","GTX 1660 SUPER","GTX 1660 Ti","GTX 1660","GTX 1650 SUPER","GTX 1650","GTX 1630"};
        private static bool Eq(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        public static VendorDevice Match(string name,string instance,string cls,string[] hardwareIds)
        {
            if(hardwareIds==null || String.IsNullOrEmpty(instance)) return null;
            var id=hardwareIds.FirstOrDefault(x=>Regex.IsMatch(x??"",@"\APCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}",RegexOptions.IgnoreCase));
            if(id==null)return null;
            var d=new VendorDevice{Name=name,Instance=instance,Class=cls,HardwareIds=hardwareIds};
            string ven=id.Substring(8,4).ToUpperInvariant();
            if(ven=="10DE" && Eq(cls,"Display")){
                d.Vendor="NVIDIA";d.Page="https://www.nvidia.com/en-us/drivers/";
                if(NvidiaModels.Any(m=>Eq(name,"NVIDIA GeForce "+m))) d.Page=NvidiaPage;
            } else if(ven=="1002" && Eq(cls,"Display")){
                d.Vendor="AMD";d.Page="https://www.amd.com/en/support/download/drivers.html";
                foreach(var model in new[]{"6600","7800 XT","7600","9070 XT"})
                    if(Eq(name,"AMD Radeon RX "+model) || Eq(name,"AMD Radeon(TM) RX "+model)){
                        string series=model[0]+"000";
                        d.Page="https://www.amd.com/en/support/downloads/drivers.html/graphics/radeon-rx/radeon-rx-"+series+"-series/amd-radeon-rx-"+model.ToLowerInvariant().Replace(' ','-')+".html";
                    }
            } else if(ven=="8086"){
                d.Vendor="Intel";d.Page="https://www.intel.com/content/www/us/en/download-center/home.html";
                if(Eq(cls,"Net") && Regex.IsMatch(name??"",@"\bEthernet\b",RegexOptions.IgnoreCase)){
                    d.Page=IntelPage;d.Download=IntelZip;d.Sha512=IntelHash;
                }
            } else if(ven=="1022"){
                d.Vendor="AMD";d.Page="https://www.amd.com/en/support/download/drivers.html";
            } else if(ven=="10EC"){
                d.Vendor="Realtek";d.Page=Eq(cls,"Net")?"https://www.realtek.com/Download/List?cate_id=584":"https://www.realtek.com/download";
            } else return null;
            return d;
        }
        public static VendorDevice[] Devices(){
            var result=new List<VendorDevice>();
            using(var search=new ManagementObjectSearcher(@"root\cimv2","SELECT Name,DeviceID,PNPClass,HardwareID FROM Win32_PnPEntity WHERE Present=True"))
            using(var rows=search.Get()) foreach(ManagementObject row in rows) using(row){
                var d=Match(row["Name"] as string,row["DeviceID"] as string,row["PNPClass"] as string,row["HardwareID"] as string[]);
                if(d!=null)result.Add(d);
            }
            return result.OrderBy(d=>d.Vendor).ThenBy(d=>d.Name).ToArray();
        }
        internal static bool Official(Uri uri,string vendor){
            if(uri==null||uri.Scheme!="https"||!uri.IsDefaultPort||!String.IsNullOrEmpty(uri.UserInfo))return false;
            string[] hosts=vendor=="NVIDIA"?new[]{"www.nvidia.com","us.download.nvidia.com","international.download.nvidia.com","download.nvidia.com"}:
                vendor=="AMD"?new[]{"www.amd.com","drivers.amd.com"}:vendor=="Intel"?new[]{"www.intel.com","downloadmirror.intel.com"}:
                vendor=="Realtek"?new[]{"www.realtek.com","download.realtek.com"}:new string[0];
            return hosts.Contains(uri.Host,StringComparer.OrdinalIgnoreCase);
        }
        private static Uri Transfer(VendorDevice d,string address,Stream output,long limit){
            var uri=new Uri(address);
            for(int i=0;i<5;i++){
                if(!Official(uri,d.Vendor))throw new InvalidDataException("Untrusted vendor URL.");
                var q=(HttpWebRequest)WebRequest.Create(uri);q.AllowAutoRedirect=false;q.UserAgent="WindowsSetupManager/"+ReleaseEngine.Version;q.Timeout=30000;q.ReadWriteTimeout=30000;
                q.Referer=d.Page;
                using(var response=(HttpWebResponse)q.GetResponse()){
                    if((int)response.StatusCode>=300&&(int)response.StatusCode<400){
                        uri=new Uri(uri,response.Headers["Location"]);continue;
                    }
                    if(response.StatusCode!=HttpStatusCode.OK || response.ContentLength>limit)throw new IOException("Unexpected response or size.");
                    using(var stream=response.GetResponseStream()){
                        var buf=new byte[65536];long total=0;int count;
                        while((count=stream.Read(buf,0,buf.Length))>0){total+=count;if(total>limit)throw new IOException("Download exceeds size limit.");output.Write(buf,0,count);}
                    }
                    return uri;
                }
            }
            throw new IOException("Redirect limit exceeded.");
        }
        internal static string FindLink(VendorDevice d,string html){
            if(d.Page==NvidiaPage && html.IndexOf("Windows 11",StringComparison.OrdinalIgnoreCase)>=0 &&
                html.IndexOf(d.Name,StringComparison.OrdinalIgnoreCase)>=0){
                var m=Regex.Match(html,@"url=(/Windows/[0-9.]+/[0-9.]+-desktop-win10-win11-64bit-[a-z-]+-dch-whql\.exe)",RegexOptions.IgnoreCase);
                if(m.Success)return "https://us.download.nvidia.com"+m.Groups[1].Value;
            }
            if(d.Vendor=="AMD" && d.Page.Contains("/graphics/radeon-rx/")){
                var m=Regex.Match(html,@"https://drivers\.amd\.com/drivers/whql-amd-software-adrenalin-edition-[0-9.]+-win11-[a-z0-9-]+\.exe",RegexOptions.IgnoreCase);
                if(m.Success)return m.Value;
            }
            return null;
        }
        public static VendorDevice Search(VendorDevice choice){
            var d=Devices().SingleOrDefault(x=>Eq(x.Instance,choice.Instance));
            if(d==null)throw new InvalidOperationException("Device changed.");
            if(d.Download!=null)return d; // pinned Intel catalog record; archive hash is independently verified
            if(d.Page==NvidiaPage || d.Page.Contains("/graphics/radeon-rx/")){
                using(var stream=new MemoryStream()){
                    Transfer(d,d.Page,stream,4*1024*1024);
                    d.Download=FindLink(d,Encoding.UTF8.GetString(stream.ToArray()));
                }
            }
            return d;
        }
        private static string Hash(string file,HashAlgorithm algorithm){
            using(algorithm)using(var stream=File.OpenRead(file))return BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-","");
        }
        public static string Download(VendorDevice choice,bool en){
            using(var result=DownloadDetailed(choice,en))return result.Report;
        }
        public static VendorInspection DownloadDetailed(VendorDevice choice,bool en){
            var d=Search(choice);
            if(d.Download==null || !Eq(d.Download,choice.Download))throw new InvalidOperationException("Offer changed. Repeat search.");
            string extension=Path.GetExtension(new Uri(d.Download).AbsolutePath);
            if(!Eq(extension,".zip")&&!Eq(extension,".exe"))throw new InvalidDataException("Unsupported payload.");
            string folder=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WindowsSetupManager","VendorDownloads",Guid.NewGuid().ToString("N"))).FullName;
            string file=Path.Combine(folder,"driver"+extension);
            string temporary=Path.Combine(folder,"driver.partial");
            VendorInspection result=null;
            try{
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))Transfer(d,d.Download,stream,3L*1024*1024*1024);
                if(d.Sha512!=null && !Eq(Hash(temporary,SHA512.Create()),d.Sha512))throw new InvalidDataException("Vendor SHA512 mismatch.");
                result=InspectPayload(d,temporary,extension,en,false);
                string digest=Hash(temporary,SHA256.Create());
                File.Move(temporary,file);
                result.Report+=Environment.NewLine+file+Environment.NewLine+"SHA256: "+digest;
                return result;
            }catch{if(result!=null)result.Dispose();File.Delete(temporary);throw;}
        }
        public static string Inspect(VendorDevice d,string file,bool en){
            using(var result=InspectDetailed(d,file,en))return result.Report;
        }
        public static VendorInspection InspectDetailed(VendorDevice d,string file,bool en){
            if(Directory.Exists(file))return new VendorInspection(CheckInfFolder(d,file,en));
            return InspectPayload(d,file,Path.GetExtension(file),en,true);
        }
        private static VendorInspection InspectPayload(VendorDevice d,string file,string extension,bool en,bool makeSnapshot){
            if(Eq(extension,".exe")){
                if(VendorPackage.SupportsExtraction(d))return VendorPackage.Inspect(d,file,en,makeSnapshot);
                string signer=VendorSignature.Publisher(file,d.Vendor);
                return new VendorInspection(signer+Environment.NewLine+(en?"Publisher verified. Hardware ID and catalog compatibility of embedded INF remain unverified. WSM never executes this package.":"Издатель проверен. Совместимость Hardware ID и каталог вложенного INF ещё не подтверждены. WSM не запускает этот пакет."));
            }
            if(!Eq(extension,".zip"))throw new InvalidDataException("ZIP or EXE required.");
            string folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"WSM-vendor-"+Guid.NewGuid().ToString("N"))).FullName;
            try{
                ExtractZip(file,folder);
                return new VendorInspection(CheckInfFolder(d,folder,en));
            }finally{Directory.Delete(folder,true);}
        }
        private static string CheckInfFolder(VendorDevice d,string folder,bool en){
            var matches=new List<string>();
            foreach(string inf in Directory.EnumerateFiles(folder,"*.inf",SearchOption.AllDirectories)){
                if(VendorSignature.InfMatches(inf,d.Class) && d.HardwareIds.Any(id=>InfModels.Supports(inf,id)))
                    matches.Add(Path.GetFileName(inf));
            }
            if(matches.Count==0)throw new InvalidDataException(en?"No matching signed INF for this hardware and OS.":"Подписанный INF для этого Hardware ID и ОС не найден.");
            return (en?"Matching catalog-signed INF: ":"Совпадающие INF с проверенной подписью каталога: ")+String.Join(", ",matches.Distinct())+
                Environment.NewLine+(en?"No driver was installed.":"Драйвер не установлен.");
        }
        internal static void ExtractZip(string file,string folder){
            using(var zip=ZipFile.OpenRead(file)){
                if(zip.Entries.Count>12000)throw new InvalidDataException("Archive count limit.");
                long bytes=0;string root=Path.GetFullPath(folder)+Path.DirectorySeparatorChar;
                foreach(var entry in zip.Entries){
                    string name=entry.FullName.Replace('/','\\').TrimEnd('\\');
                    if(String.IsNullOrEmpty(name) || name.Split('\\').Any(part=>String.IsNullOrWhiteSpace(part)||part=="."||part==".."||part.EndsWith(".")||part.EndsWith(" ")||
                        part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || Regex.IsMatch(part,@"\A(?:CON|NUL|PRN|AUX|COM[0-9]|LPT[0-9])(?:\.|\z)",RegexOptions.IgnoreCase)))throw new InvalidDataException("Unsafe ZIP entry.");
                    var path=Path.GetFullPath(Path.Combine(folder,name));
                    if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase) || entry.FullName.Contains(":"))throw new InvalidDataException("Unsafe ZIP path.");
                    bytes=checked(bytes+entry.Length);if(bytes>4L*1024*1024*1024)throw new InvalidDataException("Archive size limit.");
                    if(String.IsNullOrEmpty(entry.Name)){Directory.CreateDirectory(path);continue;}
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    entry.ExtractToFile(path,false);
                }
            }
        }
    }
}
