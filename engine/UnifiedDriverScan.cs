using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Threading.Tasks;

namespace Wsm
{
    public sealed class UnifiedDriverResult
    {
        public DriverCandidate[] Local=new DriverCandidate[0];
        public VendorDevice[] Vendors=new VendorDevice[0];
        public UnifiedDriverOffer[] Offers=new UnifiedDriverOffer[0];
        public string[] Errors=new string[0];
        public int DeviceCount;
    }

    public sealed class UnifiedDriverOffer
    {
        public string Title,Detail,Device,Instance,CurrentVersion,CurrentInf,Source,Status,WuaKey;
        public string OriginalKey,ClassGuid;
        public bool BatchEligible;
        public VendorDevice Vendor;
        public DriverCandidate Candidate;
    }

    internal sealed class DriverUpdateOffer
    {
        internal string Key,Title,Class,HardwareId,Manufacturer;
        internal bool StageAllowed;
    }

    internal sealed class DriverInventory
    {
        internal string Name,Instance,Class,Inf,Version,Provider;
        internal string[] HardwareIds,CompatibleIds;
        internal uint? Problem;
    }

    internal static class UnifiedDriverScan
    {
        private static bool Eq(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
        private static string T(bool en,string ru,string english){return en?english:ru;}

        internal static bool Newer(DriverCandidate candidate)
        {
            Version current,target;
            return !String.IsNullOrWhiteSpace(candidate.Provider) && Eq(candidate.Provider,candidate.CurrentProvider) &&
                Version.TryParse(candidate.CurrentVersion,out current) && Version.TryParse(candidate.Version,out target) && target>current;
        }

        // Each source is optional; a failed provider must not hide valid results from others.
        private static TItem[] Collect<TItem>(string source,Func<TItem[]> action,List<string> errors)
        {
            try{return action()??new TItem[0];}
            catch(Exception e){
                lock(errors) errors.Add(source+": "+e.GetBaseException().Message);
                return new TItem[0];
            }
        }

        internal static UnifiedDriverResult Scan(bool en)
        {
            return Scan(en,System.Threading.CancellationToken.None,null);
        }

        internal static UnifiedDriverResult Scan(bool en,System.Threading.CancellationToken token,IProgress<int> stage)
        {
            token.ThrowIfCancellationRequested();
            var errors=new List<string>();
            var inventory=Task.Run(()=>Collect("PnP",SystemEngine.DriverInventorySnapshot,errors));
            var local=Task.Run(()=>Collect("Driver Store",DriverNative.List,errors));
            var wua=Task.Run(()=>Collect("Windows Update",()=>SystemEngine.DriverOffers(en),errors));
            var vendors=Task.Run(()=>Collect(T(en,"Производители","Manufacturers"),()=>VendorDrivers.SearchAll(VendorDrivers.Devices()),errors));
            Task.WaitAll(inventory,local,wua,vendors);
            token.ThrowIfCancellationRequested();
            if(stage!=null)stage.Report(1);
            var offers=vendors.Result;
            // Catalog is a fallback for supported Realtek devices without a WUA offer.
            // Limit external metadata lookups and keep the manufacturer's portal when no
            // exact package is confirmed. The search never downloads a driver.
            var fallback=offers.Where(v=>v.Vendor=="Realtek" && String.IsNullOrWhiteSpace(v.Download) &&
                VendorPackage.SupportsExtraction(v) && !wua.Result.Any(u=>(v.HardwareIds??new string[0])
                    .Concat(v.CompatibleIds??new string[0]).Contains(u.HardwareId,StringComparer.OrdinalIgnoreCase))).Take(2).ToArray();
            if(fallback.Length>0){
                var catalog=Collect("Microsoft Update Catalog",()=>VendorDrivers.SearchAll(fallback,true),errors);
                var byId=catalog.ToDictionary(x=>x.Instance,StringComparer.OrdinalIgnoreCase);
                offers=offers.Select(v=>byId.ContainsKey(v.Instance)?byId[v.Instance]:v).ToArray();
            }
            token.ThrowIfCancellationRequested();
            if(stage!=null)stage.Report(2);
            var result=Compose(inventory.Result,local.Result,wua.Result,offers,en);
            // Resolve the signed original only for proposals that could join the queue.
            foreach(var group in result.Offers.Where(o=>o.BatchEligible&&o.Candidate==null).GroupBy(o=>o.Instance,StringComparer.OrdinalIgnoreCase)) {
                token.ThrowIfCancellationRequested();
                try {
                    var original=DriverNative.GetVerifiedOriginal(group.Key);
                    foreach(var row in group) {
                        if(!Eq(row.CurrentInf,original.CurrentInf)||!Eq(row.CurrentVersion,original.CurrentVersion)||!Eq(row.ClassGuid,original.ClassGuid))
                            throw new InvalidOperationException("The original driver changed during search.");
                        row.OriginalKey=DriverTicket.OriginalKey(original);
                    }
                }catch(Exception error){
                    foreach(var row in group){row.BatchEligible=false;row.OriginalKey=null;row.Detail+=Environment.NewLine+
                        T(en,"Автоматическое обновление недоступно: ","Automatic update unavailable: ")+error.GetBaseException().Message;}
                }
            }
            token.ThrowIfCancellationRequested();
            result.Errors=errors.ToArray();
            return result;
        }

        private static UnifiedDriverOffer Offer(DriverInventory device,string source,string status,string title,string detail)
        {
            return new UnifiedDriverOffer{Device=device==null?"":device.Name,Instance=device==null?"":device.Instance,
                CurrentVersion=device==null?null:device.Version,CurrentInf=device==null?null:device.Inf,
                Source=source,Status=status,Title=title,Detail=detail,ClassGuid=device==null?null:DriverTicket.ClassId(device.Class)};
        }

        private static bool Eligible(DriverInventory d,DriverUpdateOffer offer)
        {
            // Initial installations have no original INF to restore. They are listed for
            // diagnosis and Windows' official workflow rather than queued here.
            return offer.StageAllowed && d.Problem==0 && !String.IsNullOrWhiteSpace(d.Inf)
                && !String.IsNullOrWhiteSpace(d.Version) && Eq(d.Class,offer.Class)
                && DriverTicket.CanStageClass(d.Class)
                && (!Eq(d.Class,"System") || DriverTicket.IsChipset(d.Instance,d.CompatibleIds??new string[0]));
        }

        internal static UnifiedDriverResult Compose(DriverInventory[] devices,DriverCandidate[] local,DriverUpdateOffer[] updates,VendorDevice[] vendors,bool en)
        {
            var result=new UnifiedDriverResult{DeviceCount=devices.Length,Local=local,Vendors=vendors};
            var rows=new List<UnifiedDriverOffer>();
            var byInstance=devices.Where(d=>!String.IsNullOrWhiteSpace(d.Instance))
                .GroupBy(d=>d.Instance,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
            foreach(var d in devices)
            {
                if(d.Problem==28)
                    rows.Add(Offer(d,"Windows","missing",T(en,"Драйвер не установлен","Driver missing"),
                        T(en,"Код PnP 28. Выберите официальный источник Windows или OEM; исходного INF для отката нет.","PnP code 28. Use Windows or OEM official installation; there is no original INF to restore.")));
                else if(d.Problem.HasValue && d.Problem.Value!=0)
                    rows.Add(Offer(d,"Windows","problem",T(en,"Проблема устройства","Device issue"),"PnP "+d.Problem.Value));
            }
            foreach(var c in local)
            {
                DriverInventory d;
                byInstance.TryGetValue(c.Instance??"",out d);
                var row=Offer(d,"Driver Store",Newer(c)?"update":"alternate",c.Provider+" "+c.Version,
                    c.CurrentInf+" → "+c.Inf+" • "+T(en,"Ранг","Rank")+" 0x"+c.Rank.ToString("X8"));
                row.Device=c.Name;row.Instance=c.Instance;row.CurrentVersion=c.CurrentVersion;row.CurrentInf=c.CurrentInf;row.Candidate=c;
                row.ClassGuid=c.ClassGuid;row.OriginalKey=DriverTicket.OriginalKey(c);row.BatchEligible=true;
                rows.Add(row);
            }
            foreach(var u in updates)
            {
                var matches=devices.Where(d=>!String.IsNullOrWhiteSpace(u.HardwareId)&&
                    ((d.HardwareIds??new string[0]).Concat(d.CompatibleIds??new string[0])).Contains(u.HardwareId,StringComparer.OrdinalIgnoreCase)).ToArray();
                if(matches.Length==0){
                    rows.Add(Offer(null,"Windows Update","unavailable",u.Title,T(en,"Не удалось сопоставить Hardware ID с присутствующим устройством.","No present device matched this Hardware ID.")+" "+u.HardwareId));
                    continue;
                }
                foreach(var d in matches)
                {
                    bool stage=Eligible(d,u);
                    var row=Offer(d,"Windows Update","wua",u.Title,u.HardwareId+" • "+u.Manufacturer+Environment.NewLine+
                        (stage?T(en,"Предложение Windows Update; подпись, ранг и исходный пакет проверяются после подготовки.","Windows Update offer; signature, rank and original package are checked after staging."):
                               T(en,"Автоматическая очередь недоступна для этого состояния; используйте Windows Update или OEM.","Automatic queue unavailable for this device state; use Windows Update or OEM.")));
                    row.WuaKey=stage?u.Key:null;
                    row.BatchEligible=stage;
                    rows.Add(row);
                }
            }
            foreach(var v in vendors)
            {
                if(!VendorPackage.SupportsExtraction(v) && String.IsNullOrWhiteSpace(v.Download))continue;
                DriverInventory d;
                byInstance.TryGetValue(v.Instance??"",out d);
                string version=String.IsNullOrWhiteSpace(v.PackageVersion)?"":(" • "+v.PackageVersion);
                string detail=!String.IsNullOrWhiteSpace(v.SearchError)?v.SearchError:
                    !String.IsNullOrWhiteSpace(v.Download)?T(en,"Доступен официальный пакет. Версия пакета и Hardware ID проверяются по INF после загрузки.","Official package available. INF version and exact Hardware ID are checked after download."):
                    (v.Vendor=="Realtek" && !String.IsNullOrWhiteSpace(v.Portal)?
                        T(en,"Официальный пакет Realtek найден. Для скачивания требуется проверка на сайте производителя.","Official Realtek package found. Download requires verification on the vendor website."):
                        T(en,"Официальный каталог. Прямая загрузка или совместимость пока не подтверждена.","Official catalog. Direct download or compatibility has not been confirmed."));
                if(!String.IsNullOrWhiteSpace(v.CatalogError))detail+=Environment.NewLine+"Microsoft Update Catalog: "+v.CatalogError;
                string status=!String.IsNullOrWhiteSpace(v.Download)?"vendor":!String.IsNullOrWhiteSpace(v.Portal)?"portal":"unavailable";
                var row=Offer(d,String.IsNullOrWhiteSpace(v.CatalogSource)?v.Vendor:"Microsoft Update Catalog",status,v.Name+version,detail);
                row.BatchEligible=d!=null&&d.Problem==0&&!String.IsNullOrWhiteSpace(d.Inf)&&!String.IsNullOrWhiteSpace(d.Version)&&
                    Eq(d.Class,v.Class)&&VendorPackage.SupportsExtraction(v)&&String.IsNullOrEmpty(v.SearchError)&&!String.IsNullOrEmpty(v.Download);
                row.Device=v.Name;row.Instance=v.Instance;row.Vendor=v;rows.Add(row);
            }
            var order=new[]{"missing","problem","update","wua","vendor","alternate","portal","unavailable"};
            result.Offers=rows.OrderBy(r=>Array.IndexOf(order,r.Status)).ThenBy(r=>r.Device,StringComparer.CurrentCultureIgnoreCase).ThenBy(r=>r.Title,StringComparer.CurrentCultureIgnoreCase).ToArray();
            return result;
        }
    }

    public static partial class SystemEngine
    {
        internal static DriverInventory[] DriverInventorySnapshot()
        {
            var byInstance=new Dictionary<string,DriverInventory>(StringComparer.OrdinalIgnoreCase);
            foreach(var row in Query(Cim,"SELECT Name,DeviceID,PNPClass,HardwareID,CompatibleID,ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present=True"))
            {
                var id=row["DeviceID"] as string;
                if(String.IsNullOrWhiteSpace(id))continue;
                var code=row["ConfigManagerErrorCode"];
                byInstance[id]=new DriverInventory{Name=row["Name"] as string??id,Instance=id,Class=row["PNPClass"] as string,
                    HardwareIds=row["HardwareID"] as string[],CompatibleIds=row["CompatibleID"] as string[],Problem=code==null?(uint?)null:Convert.ToUInt32(code)};
            }
            foreach(var row in Query(Cim,"SELECT DeviceID,InfName,DriverVersion,DriverProviderName FROM Win32_PnPSignedDriver"))
            {
                DriverInventory device;
                if(row["DeviceID"] is string && byInstance.TryGetValue((string)row["DeviceID"],out device))
                {
                    device.Inf=row["InfName"] as string;device.Version=row["DriverVersion"] as string;device.Provider=row["DriverProviderName"] as string;
                }
            }
            return byInstance.Values.ToArray();
        }

        internal static DriverUpdateOffer[] DriverOffers(bool en)
        {
            var result=new List<DriverUpdateOffer>();
            UpdateList(true,true,en,false,result);
            return result.ToArray();
        }
    }
}
