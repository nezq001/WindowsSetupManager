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
using System.Threading.Tasks;

namespace Wsm
{
    public sealed class VendorDevice
    {
        public string Vendor, Name, Instance, Class, Page, Download, Sha512, Sha256;
        public string PackageVersion, SearchError, Portal, PortalMessage, CatalogSource, CatalogError;
        public long CatalogBytes;
        public string[] HardwareIds, CompatibleIds;
    }

    public static class VendorDrivers
    {
        private const string IntelPage="https://www.intel.com/content/www/us/en/download/727998/intel-network-adapter-driver-for-microsoft-windows-11.html";
        private const string IntelZip="https://downloadmirror.intel.com/931390/Wired_driver_31.3_x64.zip";
        private const string IntelHash="3621b7dce617cb57b1e243bccf1defa5cacc8c9f1b8857c9ca1e71591eabe8bd64259cdadfdfe6041b7eca10c8324657a86592c4f758bb5d0af8c114bee24cd4";
        // Stable official download-center records. Package versions are not device driver versions.
        private const string IntelWifiPage="https://www.intel.com/content/www/us/en/download/18231/intel-proset-wireless-software-and-wi-fi-drivers-for-it-administrators.html";
        private const string IntelWifiZip="https://downloadmirror.intel.com/933046/WiFi-24.90.0-Driver64-Win10-Win11.zip";
        private const string IntelWifiHash="692f884d56e77c7275d42085c93af41b62d426f2044e20612f1de762d969b7eb598cb20251306ec2018e0496b4ff59b4e0834302fa4158f8998d060f575b0dd0";
        private const string IntelArcPage="https://www.intel.com/content/www/us/en/download/785597/intel-graphics-software.html";
        private const string IntelArcExe="https://downloadmirror.intel.com/934965/gfx_win_101.9261.exe";
        private const string IntelArcHash="002106c0f59986fbb9c393291b4554540915f54264e02d7e9f08b7b45de07f761e921ade371fcae584d929affde04680b3b8ecb5855381e855edeb259a3288d7";
        private const string RealtekPciPage="https://www.realtek.com/Download/List?cate_id=584";
        private const string RealtekUsbPage="https://www.realtek.com/Download/List?cate_id=585";
        private const string RealtekAudioPage="https://www.realtek.com/Download/List?cate_id=593&menu_id=29";
        private const string NvidiaPage="https://www.nvidia.com/download/driverResults.aspx/288950/en-us/1000/";
        private static readonly string[] NvidiaModels={"RTX 5090","RTX 5080","RTX 5070 Ti","RTX 5070","RTX 5060 Ti","RTX 5060","RTX 5050","RTX 4090","RTX 4080 SUPER","RTX 4080","RTX 4070 Ti SUPER","RTX 4070 Ti","RTX 4070 SUPER","RTX 4070","RTX 4060 Ti","RTX 4060","RTX 3090 Ti","RTX 3090","RTX 3080 Ti","RTX 3080","RTX 3070 Ti","RTX 3070","RTX 3060 Ti","RTX 3060","RTX 3050","RTX 2080 Ti","RTX 2080 SUPER","RTX 2080","RTX 2070 SUPER","RTX 2070","RTX 2060 SUPER","RTX 2060","GTX 1660 SUPER","GTX 1660 Ti","GTX 1660","GTX 1650 SUPER","GTX 1650","GTX 1630"};
        private static bool Eq(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        public static VendorDevice Match(string name,string instance,string cls,string[] hardwareIds,string[] compatibleIds=null)
        {
            if(hardwareIds==null || String.IsNullOrEmpty(instance)) return null;
            // Choose the enumerated device's own hardware identifier, never its subsystem vendor.
            var pci=hardwareIds.Select(x=>Regex.Match(x??"",@"\APCI\\VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})(?:&|\z)",RegexOptions.IgnoreCase)).FirstOrDefault(m=>m.Success);
            var usb=hardwareIds.Select(x=>Regex.Match(x??"",@"\AUSB\\VID_0BDA&PID_([0-9A-F]{4})(?:&|\z)",RegexOptions.IgnoreCase)).FirstOrDefault(m=>m.Success);
            var audio=hardwareIds.Any(x=>Regex.IsMatch(x??"",@"\A(?:HDAUDIO|INTELAUDIO)\\FUNC_01&VEN_10EC&DEV_[0-9A-F]{4}(?:&|\z)",RegexOptions.IgnoreCase));
            string ven=pci==null?null:pci.Groups[1].Value.ToUpperInvariant();
            var d=new VendorDevice{Name=name,Instance=instance,Class=cls,HardwareIds=hardwareIds,CompatibleIds=compatibleIds??new string[0]};
            if(ven=="1AF4" && VendorSignature.DeviceAllowed("VirtIO",cls,instance,hardwareIds,compatibleIds)){
                d.Vendor="VirtIO";d.Page="https://fedorapeople.org/groups/virt/virtio-win/direct-downloads/archive-virtio/virtio-win-0.1.302-1/";
            } else if(ven=="10DE" && Eq(cls,"Display")){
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
                if(Eq(cls,"Net") && (Regex.IsMatch(name??"",@"\bEthernet\b",RegexOptions.IgnoreCase) ||
                    d.CompatibleIds.Any(x=>Regex.IsMatch(x??"",@"\APCI\\CC_0200(?:[0-9A-F]{2})?\z",RegexOptions.IgnoreCase)))){
                    Pinned(d,IntelPage,IntelZip,IntelHash,"31.3");
                } else if(Eq(cls,"Net") && Regex.IsMatch(name??"",@"\b(?:BE21[13]|BE20[012]|AX22[1]|AX4[1]1|AX21[01]|AX23[1]|AX20[13]|AX101|9560|946[12]|9260)\b",RegexOptions.IgnoreCase)){
                    Pinned(d,IntelWifiPage,IntelWifiZip,IntelWifiHash,"24.90.0");
                } else if(Eq(cls,"Display") && Regex.IsMatch(name??"",@"\bArc(?:\(TM\)|™)?\s+(?:(?:A(?:310|350M|370M|380|530M|550M|570M|580|730M|750|770M?)|B570|B580)\b|(?:130|140|370|390)[TV]?\b|Graphics\b)",RegexOptions.IgnoreCase)){
                    Pinned(d,IntelArcPage,IntelArcExe,IntelArcHash,"32.0.101.9261");
                } else if(Eq(cls,"System") && DriverTicket.IsChipset(instance,d.CompatibleIds)){
                    d.Page="https://www.intel.com/content/www/us/en/download/19347/intel-chipset-device-software.html";
                    d.PortalMessage="Chipset utility portal. No verified driver-only automatic source.";
                }
            } else if(ven=="1022"){
                d.Vendor="AMD";d.Page="https://www.amd.com/en/support/download/drivers.html";
            } else if(ven=="10EC" || (usb!=null && Eq(cls,"Net")) || (audio && Eq(cls,"Media"))){
                d.Vendor="Realtek";d.Page="https://www.realtek.com/download";
                if(Eq(cls,"Net") && pci!=null && (new[]{"8127","8126","8125","8168","8161","8136"}.Contains(pci.Groups[2].Value,StringComparer.OrdinalIgnoreCase) ||
                    d.CompatibleIds.Any(x=>Regex.IsMatch(x??"",@"\APCI\\CC_0200(?:[0-9A-F]{2})?\z",RegexOptions.IgnoreCase)))){
                    d.Page=RealtekPciPage;
                } else if(Eq(cls,"Net") && usb!=null && new[]{"8152","8153","8154","8156","8157","8159"}.Contains(usb.Groups[1].Value,StringComparer.OrdinalIgnoreCase)){
                    d.Page=RealtekUsbPage;
                }else if(Eq(cls,"Media") && audio){
                    d.Page=RealtekAudioPage;
                    d.PortalMessage="Realtek audio portal lists generic legacy Windows 10 packages. Use Windows Update or your computer manufacturer for Windows 11.";
                }
            } else return null;
            if(d.Download==null && d.PortalMessage==null)
                d.PortalMessage="Official catalog only. Exact compatible driver must be verified separately.";
            return d;
        }

        private static void Pinned(VendorDevice d,string page,string download,string sha512,string version){
            d.Page=page;d.Download=download;d.Sha512=sha512;d.PackageVersion=version;
        }

        public static VendorDevice[] Devices(){
            var result=new List<VendorDevice>();
            using(var search=new ManagementObjectSearcher(@"root\cimv2","SELECT Name,DeviceID,PNPClass,HardwareID,CompatibleID FROM Win32_PnPEntity WHERE Present=True"))
            using(var rows=search.Get()) foreach(ManagementObject row in rows) using(row){
                var d=Match(row["Name"] as string,row["DeviceID"] as string,row["PNPClass"] as string,row["HardwareID"] as string[],row["CompatibleID"] as string[]);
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
                Guid catalogId;
                bool catalog=d.Vendor=="Realtek" && Guid.TryParse(d.CatalogSource,out catalogId) && Eq(uri.AbsoluteUri,d.Download) &&
                    IsCatalogCab(uri) && Regex.IsMatch(d.Sha256??"",@"\A[0-9A-Fa-f]{64}\z");
                if(!Official(uri,d.Vendor)&&!catalog)throw new InvalidDataException("Untrusted vendor URL.");
                var q=(HttpWebRequest)WebRequest.Create(uri);q.AllowAutoRedirect=false;q.UserAgent="Winluma/"+ReleaseEngine.Version;q.Timeout=limit<=4*1024*1024?10000:30000;q.ReadWriteTimeout=q.Timeout;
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
        private static bool SearchablePage(VendorDevice d){
            return d.Page==NvidiaPage || (d.Vendor=="AMD"&&d.Page.Contains("/graphics/radeon-rx/")) ||
                d.Page==RealtekPciPage || d.Page==RealtekUsbPage;
        }
        internal static bool ReadRealtekOffer(VendorDevice d,string html){
            if(d.Page!=RealtekPciPage && d.Page!=RealtekUsbPage)return false;
            string description=d.Page==RealtekPciPage?"Win11 Auto Installation Program (NetAdapterCx)":"Win11 and Windows server 2025 Auto Installation Program (NetAdapterCx)";
            foreach(Match row in Regex.Matches(html,@"<tr\b[^>]*>(.*?)</tr>",RegexOptions.IgnoreCase|RegexOptions.Singleline)){
                var cells=Regex.Matches(row.Groups[1].Value,@"<td\b[^>]*>(.*?)</td>",RegexOptions.IgnoreCase|RegexOptions.Singleline);
                if(cells.Count!=5)continue;
                string text=WebUtility.HtmlDecode(Regex.Replace(cells[1].Groups[1].Value,"<[^>]*>","")).Trim();
                string version=WebUtility.HtmlDecode(cells[2].Groups[1].Value).Trim();
                if(!Eq(text,description)||!Regex.IsMatch(version,@"\A[0-9Xx]+(?:\.[0-9Xx]+)+\z"))continue;
                var link=Regex.Match(WebUtility.HtmlDecode(cells[0].Groups[1].Value),@"href\s*=\s*[""'](/Download/ToDownload\?[^""']+)[""']",RegexOptions.IgnoreCase);
                if(!link.Success)continue;
                // This is a portal link, not a downloadable payload. The user completes any verification on the vendor site.
                var uri=new Uri(new Uri(d.Page),link.Groups[1].Value);
                if(!Official(uri,"Realtek")||!Eq(uri.AbsolutePath,"/Download/ToDownload"))continue;
                var query=uri.Query.TrimStart('?').Split('&');
                if(query.Length!=3||!query.Any(x=>Eq(x,"mode=first"))||!query.Any(x=>Eq(x,"type=direct"))||
                    !query.Any(x=>Regex.IsMatch(x,@"\Adownloadid=[0-9]+\z",RegexOptions.IgnoreCase)))continue;
                d.Portal=uri.AbsoluteUri;d.PackageVersion=version;
                d.PortalMessage="Official Realtek package portal requires user verification. Automatic OEM-signed offers are searched through Windows Update.";
                return true;
            }
            return false;
        }
        private static void ReadPage(VendorDevice d,string html){
            if(d.Vendor=="Realtek"){
                ReadRealtekOffer(d,html);
                return;
            }
            d.Download=FindLink(d,html);
            if(d.Download==null)return;
            d.PortalMessage=null;
            string filename=Path.GetFileName(new Uri(d.Download).AbsolutePath);
            var version=Regex.Match(filename,@"(?:^|edition-)([0-9]+(?:\.[0-9]+)+)-",RegexOptions.IgnoreCase);
            if(version.Success)d.PackageVersion=version.Groups[1].Value;
        }
        private const string MicrosoftCatalog="https://www.catalog.update.microsoft.com/";
        internal static bool IsCatalogCab(Uri uri){
            return uri!=null && uri.Scheme=="https" && uri.IsDefaultPort && String.IsNullOrEmpty(uri.UserInfo) &&
                Eq(uri.Host,"catalog.s.download.windowsupdate.com") && String.IsNullOrEmpty(uri.Query) && String.IsNullOrEmpty(uri.Fragment) &&
                Regex.IsMatch(uri.AbsolutePath,@"\A/d/msdownload/update/driver/drvs/[0-9]{4}/[0-9]{2}/[a-f0-9-]+_[a-f0-9]{40}\.cab\z",RegexOptions.IgnoreCase);
        }
        private static string CatalogRequest(string relative,string post=null){
            // The public Search, Details and Download dialog pages used by the browser.
            var q=(HttpWebRequest)WebRequest.Create(new Uri(new Uri(MicrosoftCatalog),relative));
            q.AllowAutoRedirect=false;q.Timeout=6000;q.ReadWriteTimeout=6000;
            q.UserAgent="Winluma/"+ReleaseEngine.Version;
            if(post!=null){
                byte[] bytes=Encoding.UTF8.GetBytes(post);
                q.Method="POST";q.ContentType="application/x-www-form-urlencoded";q.ContentLength=bytes.Length;
                using(var stream=q.GetRequestStream())stream.Write(bytes,0,bytes.Length);
            }
            using(var response=(HttpWebResponse)q.GetResponse()){
                const int limit=4*1024*1024;
                if(response.StatusCode!=HttpStatusCode.OK||response.ContentLength>limit)throw new IOException("Unexpected catalog response.");
                using(var stream=response.GetResponseStream())using(var output=new MemoryStream()){
                    byte[] buffer=new byte[65536];int n;
                    while((n=stream.Read(buffer,0,buffer.Length))>0){
                        if(output.Length+n>limit)throw new IOException("Catalog response too large.");
                        output.Write(buffer,0,n);
                    }
                    return Encoding.UTF8.GetString(output.ToArray());
                }
            }
        }
        private static string CatalogKey(VendorDevice d){
            if(d.Vendor!="Realtek"||(!Eq(d.Class,"Net")&&!Eq(d.Class,"Media")))return null;
            // Hardware product identifiers only, never per-machine instance or serial strings.
            return d.HardwareIds.FirstOrDefault(x=>Regex.IsMatch(x??"",
                @"\A(?:PCI\\VEN_10EC&DEV_[0-9A-F]{4}&SUBSYS_[0-9A-F]{8}&REV_[0-9A-F]{2}|USB\\VID_0BDA&PID_[0-9A-F]{4}&REV_[0-9A-F]{4}|(?:HDAUDIO|INTELAUDIO)\\FUNC_01&VEN_10EC&DEV_[0-9A-F]{4}&SUBSYS_[0-9A-F]{8}&REV_[0-9A-F]{4})\z",RegexOptions.IgnoreCase));
        }
        private static string CatalogText(string html,string id,string tag="span"){
            var value=Regex.Match(html,"<"+tag+"\\b[^>]*\\bid=[\"']"+Regex.Escape(id)+"[\"'][^>]*>(.*?)</"+tag+">",RegexOptions.IgnoreCase|RegexOptions.Singleline);
            return value.Success?WebUtility.HtmlDecode(Regex.Replace(value.Groups[1].Value,"<[^>]*>","")).Trim():null;
        }
        internal static string CatalogVersion(VendorDevice d,string html,int build){
            string key=CatalogKey(d);
            if(key==null||!Regex.IsMatch(html,@"\bid=[""']ScopedViewHandler_labelArchitecture_Separator[""'][^>]*>Architecture:</span>\s*AMD64\s*</div>",RegexOptions.IgnoreCase))return null;
            string provider=CatalogText(html,"ScopedViewHandler_driverProvider");
            if(!Eq(provider,"Realtek")&&!Eq(provider,"Realtek Semiconductor Corp.")&&!Eq(provider,"Realtek Semiconductor Corp"))return null;
            if(!Eq(CatalogText(html,"ScopedViewHandler_driverClass"),Eq(d.Class,"Net")?"Networking":"Sound"))return null;
            string products=CatalogText(html,"productsDiv","div");
            if(products==null||build<22000)return null;
            var matches=Regex.Matches(products,@"Windows 11 Client(?:, version ([0-9]{2}H[12]) and later)?, (?:Upgrade & )?Servicing Drivers",RegexOptions.IgnoreCase);
            bool compatible=false;
            foreach(Match item in matches){
                string release=item.Groups[1].Value.ToUpperInvariant();
                int minimum=release==""||release=="21H2"?22000:release=="22H2"?22621:release=="23H2"?22631:release=="24H2"?26100:release=="25H2"?26200:Int32.MaxValue;
                if(build>=minimum)compatible=true;
            }
            if(!compatible)return null;
            var ids=Regex.Match(html,@"<div\b[^>]*\bid=[""']driverhwIDs[""'][^>]*>((?:\s*<div\b[^>]*>\s*[^<]*</div>\s*)+)</div>",RegexOptions.IgnoreCase|RegexOptions.Singleline);
            if(!ids.Success||!Regex.Matches(ids.Groups[1].Value,@"<div\b[^>]*>([^<]*)</div>",RegexOptions.IgnoreCase)
                .Cast<Match>().Any(id=>Eq(WebUtility.HtmlDecode(id.Groups[1].Value).Trim(),key)))return null;
            string version=CatalogText(html,"ScopedViewHandler_version");
            Version parsed;
            return Version.TryParse(version,out parsed)?version:null;
        }
        internal static bool CatalogPayload(string html,out string url,out string sha256){
            url=null;sha256=null;
            var urls=Regex.Matches(html,@"downloadInformation\[\d+\]\.files\[\d+\]\.url\s*=\s*'([^']+)'");
            var hashes=Regex.Matches(html,@"downloadInformation\[\d+\]\.files\[\d+\]\.sha256\s*=\s*'([^']+)'");
            if(urls.Count!=1||hashes.Count!=1||!urls[0].Value.StartsWith("downloadInformation[0].files[0].")||
                !hashes[0].Value.StartsWith("downloadInformation[0].files[0]."))return false;
            Uri uri;
            if(!Uri.TryCreate(urls[0].Groups[1].Value,UriKind.Absolute,out uri)||!IsCatalogCab(uri))return false;
            try{
                byte[] hash=Convert.FromBase64String(hashes[0].Groups[1].Value);
                if(hash.Length!=32)return false;
                sha256=BitConverter.ToString(hash).Replace("-","");
                url=uri.AbsoluteUri;return true;
            }catch(FormatException){return false;}
        }
        private static void FindCatalogOffer(VendorDevice d,int build){
            string key=CatalogKey(d);
            if(key==null)return;
            string html=CatalogRequest("Search.aspx?q="+Uri.EscapeDataString(key));
            var rows=Regex.Matches(html,@"goToDetails\(""([0-9a-f-]+)""\);[^>]*>(.*?)</a>",RegexOptions.IgnoreCase|RegexOptions.Singleline)
                .Cast<Match>().Where(m=>Regex.IsMatch(m.Groups[2].Value.Trim(),@"\ARealtek(?:\s|$)",RegexOptions.IgnoreCase))
                .Take(3);
            foreach(var row in rows){
                Guid guid;
                if(!Guid.TryParse(row.Groups[1].Value,out guid))continue;
                string id=guid.ToString("D");
                long size;
                if(!Int64.TryParse(CatalogText(html,id+"_originalSize"),out size)||size<=0||size>1024L*1024*1024)continue;
                string page="ScopedViewInline.aspx?updateid="+id;
                string version=CatalogVersion(d,CatalogRequest(page),build);
                if(version==null)continue;
                string payload="[{\"size\":"+size.ToString(System.Globalization.CultureInfo.InvariantCulture)+",\"languages\":\"\",\"uidInfo\":\""+id+"\",\"updateID\":\""+id+"\"}]";
                string url,hash;
                if(!CatalogPayload(CatalogRequest("DownloadDialog.aspx","updateIDs="+Uri.EscapeDataString(payload)),out url,out hash))continue;
                d.Page=MicrosoftCatalog+page;d.Download=url;d.Sha256=hash;d.PackageVersion=version;d.CatalogBytes=size;d.CatalogSource=id;
                d.PortalMessage="Microsoft Update Catalog candidate. Exact driver version and signed INF will be verified before selection.";
                d.SearchError=null;return;
            }
        }
        public static VendorDevice[] SearchAll(VendorDevice[] devices,bool enableCatalog=false){
            if(devices==null)throw new ArgumentNullException("devices");
            // Recreate approved source mappings from device data; do not reuse arbitrary URLs from callers.
            var offers=devices.Where(d=>d!=null).Select(d=>Match(d.Name,d.Instance,d.Class,d.HardwareIds,d.CompatibleIds))
                .Where(d=>d!=null).ToArray();
            var groups=offers.Where(d=>d.Download==null && SearchablePage(d)).GroupBy(d=>d.Page,StringComparer.Ordinal).ToArray();
            System.Threading.Tasks.Parallel.ForEach(groups,new ParallelOptions{MaxDegreeOfParallelism=3},group=>{
                try{
                    using(var stream=new MemoryStream()){
                        var first=group.First();
                        Transfer(first,first.Page,stream,4*1024*1024);
                        string html=Encoding.UTF8.GetString(stream.ToArray());
                        foreach(var d in group)ReadPage(d,html);
                    }
                }catch(Exception error){
                    foreach(var d in group)d.SearchError=error.GetBaseException().Message;
                }
            });
            if(enableCatalog){
                int build;
                if(Int32.TryParse(Convert.ToString(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion","CurrentBuildNumber","0")),out build)&&build>=22000){
                    Parallel.ForEach(offers.Where(d=>d.Download==null&&CatalogKey(d)!=null).Take(2),new ParallelOptions{MaxDegreeOfParallelism=2},d=>{
                        try{FindCatalogOffer(d,build);}
                        catch(Exception error){d.CatalogError=error.GetBaseException().Message;}
                    });
                }
            }
            return offers;
        }
        public static VendorDevice Search(VendorDevice choice){
            if(choice==null)throw new ArgumentNullException("choice");
            var d=Devices().SingleOrDefault(x=>Eq(x.Instance,choice.Instance));
            if(d==null)throw new InvalidOperationException("Device changed.");
            return SearchAll(new[]{d},choice.CatalogSource!=null).Single();
        }
        private static string Hash(string file,HashAlgorithm algorithm){
            using(algorithm)using(var stream=File.OpenRead(file))return BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-","");
        }
        public static string Download(VendorDevice choice,bool en){
            using(var result=DownloadDetailed(choice,en))return result.Report;
        }
        public static VendorInspection DownloadDetailed(VendorDevice choice,bool en){
            var d=Search(choice);
            if(d.SearchError!=null)throw new IOException(d.SearchError);
            if(d.Download==null || !Eq(d.Download,choice.Download) || !Eq(d.Sha512,choice.Sha512) || !Eq(d.Sha256,choice.Sha256) ||
                !Eq(d.CatalogSource,choice.CatalogSource)||d.CatalogBytes!=choice.CatalogBytes)
                throw new InvalidOperationException("Offer changed. Repeat search.");
            string extension=Path.GetExtension(new Uri(d.Download).AbsolutePath);
            if(!Eq(extension,".zip")&&!Eq(extension,".exe")&&!(Eq(extension,".cab")&&d.CatalogSource!=null))throw new InvalidDataException("Unsupported payload.");
            string folder=Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"WindowsSetupManager","VendorDownloads",Guid.NewGuid().ToString("N"))).FullName;
            string file=Path.Combine(folder,"driver"+extension);
            string temporary=Path.Combine(folder,"driver.partial");
            VendorInspection result=null;
            try{
                using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))Transfer(d,d.Download,stream,3L*1024*1024*1024);
                if(d.CatalogSource!=null&&new FileInfo(temporary).Length!=d.CatalogBytes)throw new InvalidDataException("Catalog size mismatch.");
                if(d.Sha512!=null && !Eq(Hash(temporary,SHA512.Create()),d.Sha512))throw new InvalidDataException("Vendor SHA512 mismatch.");
                if(d.Sha256!=null && !Eq(Hash(temporary,SHA256.Create()),d.Sha256))throw new InvalidDataException("Vendor SHA256 mismatch.");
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
            if(Directory.Exists(file))return VendorPackage.SupportsExtraction(d)?VendorPackage.InspectFolder(d,file,en):new VendorInspection(CheckInfFolder(d,file,en));
            return InspectPayload(d,file,Path.GetExtension(file),en,true);
        }
        private static VendorInspection InspectPayload(VendorDevice d,string file,string extension,bool en,bool makeSnapshot){
            if((Eq(extension,".exe")||Eq(extension,".zip")||Eq(extension,".cab")) && VendorPackage.SupportsExtraction(d))
                return VendorPackage.Inspect(d,file,extension,en,makeSnapshot);
            if(Eq(extension,".exe")){

                string signer=VendorSignature.Publisher(file,d.Vendor);
                return new VendorInspection(signer+Environment.NewLine+(en?"Publisher verified. Hardware ID and catalog compatibility of embedded INF remain unverified. Winluma never executes this package.":"Издатель проверен. Совместимость Hardware ID и каталог вложенного INF ещё не подтверждены. Winluma не запускает этот пакет."));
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
                var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var entry in zip.Entries){
                    string name=entry.FullName.Replace('/','\\').TrimEnd('\\');
                    if(String.IsNullOrEmpty(name) || name.Split('\\').Any(part=>String.IsNullOrWhiteSpace(part)||part=="."||part==".."||part.EndsWith(".")||part.EndsWith(" ")||
                        part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || part.Any(c=>Char.IsControl(c)||Char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)||
                        Regex.IsMatch(part,@"\A(?:CON|NUL|PRN|AUX|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|\z)",RegexOptions.IgnoreCase)))throw new InvalidDataException("Unsafe ZIP entry.");
                    var path=Path.GetFullPath(Path.Combine(folder,name));
                    if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase) || entry.FullName.Contains(":")||!paths.Add(path))throw new InvalidDataException("Unsafe or duplicate ZIP path.");
                    bytes=checked(bytes+entry.Length);if(bytes>4L*1024*1024*1024)throw new InvalidDataException("Archive size limit.");
                    if(String.IsNullOrEmpty(entry.Name)){Directory.CreateDirectory(path);continue;}
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    entry.ExtractToFile(path,false);
                }
            }
        }
    }
}
