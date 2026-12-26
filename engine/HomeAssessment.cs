using System;
using System.Linq;
using System.Threading;

namespace Wsm
{
    public sealed class HomeAssessment
    {
        public int? DevicesWithProblems,MissingDrivers,StartupEntries,FixedVolumes,LowSpaceVolumes,CachedUpdates;
        public int? AntivirusHealth,FirewallHealth;
        public string Windows;
        public double? FreeGiB;
        public int? OptionalApps,RecentErrors;
        public int AttentionCount {
            get {return (AntivirusHealth>=2||FirewallHealth>=2?1:0)+(DevicesWithProblems>0?1:0)+(LowSpaceVolumes>0?1:0);}
        }
        public bool Incomplete {
            get {return String.IsNullOrWhiteSpace(Windows)||!DevicesWithProblems.HasValue||!MissingDrivers.HasValue||
                !AntivirusHealth.HasValue||!FirewallHealth.HasValue||AntivirusHealth==1||FirewallHealth==1||!StartupEntries.HasValue||!FreeGiB.HasValue||
                !LowSpaceVolumes.HasValue||!CachedUpdates.HasValue||!OptionalApps.HasValue||!RecentErrors.HasValue;}
        }
    }

    public static partial class SystemEngine
    {
        // Each source is independent. Null denotes an unavailable result, including
        // a failed or incomplete provider query. A local WUA lookup never goes online.
        internal static HomeAssessment AssessHome(CancellationToken cancellation,Action<int> stage=null)
        {
            var result=new HomeAssessment();
            try{result.Windows=Query(Cim,"SELECT Caption,BuildNumber FROM Win32_OperatingSystem").Select(r=>Value(r["Caption"])+" • "+Value(r["BuildNumber"])).FirstOrDefault();}catch(Exception){}
            cancellation.ThrowIfCancellationRequested();if(stage!=null)stage(1);
            try{
                var codes=Query(Cim,"SELECT ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present=True").Select(r=>r["ConfigManagerErrorCode"]==null?(int?)null:Convert.ToInt32(r["ConfigManagerErrorCode"])).ToArray();
                if(codes.Length>0&&codes.All(c=>c.HasValue)){result.DevicesWithProblems=codes.Count(c=>c!=0);result.MissingDrivers=codes.Count(c=>c==28);}
            }catch(Exception){}
            cancellation.ThrowIfCancellationRequested();if(stage!=null)stage(2);
            try{result.StartupEntries=Query(Cim,"SELECT Name FROM Win32_StartupCommand").Count();}catch(Exception){}
            cancellation.ThrowIfCancellationRequested();if(stage!=null)stage(3);
            try{
                var volumes=Query(Cim,"SELECT Size,FreeSpace FROM Win32_LogicalDisk WHERE DriveType=3").Select(r=>new{Size=r["Size"]==null?0UL:Convert.ToUInt64(r["Size"]),Free=r["FreeSpace"]==null?(ulong?)null:Convert.ToUInt64(r["FreeSpace"])}).ToArray();
                result.FixedVolumes=volumes.Length;
                if(volumes.Length>0&&volumes.All(v=>v.Size>0&&v.Free.HasValue&&v.Free.Value<=v.Size)){
                    result.LowSpaceVolumes=volumes.Count(v=>v.Free.Value/(double)v.Size<0.1);
                    result.FreeGiB=volumes.Sum(v=>(double)v.Free.Value)/1073741824d;
                }
            }catch(Exception){}
            cancellation.ThrowIfCancellationRequested();if(stage!=null)stage(4);
            result.AntivirusHealth=SecurityHealthCode(4);result.FirewallHealth=SecurityHealthCode(1);
            cancellation.ThrowIfCancellationRequested();if(stage!=null)stage(5);
            try{
                using(var reader=new WindowsLocalEventReader("System","*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= 86400000]]]")){
                    int count=0;
                    while(count<100){
                        using(var record=reader.Read(TimeSpan.FromSeconds(2),cancellation)){
                            if(record==null)break;
                            count++;
                        }
                    }
                    reader.VerifyComplete();result.RecentErrors=count;
                }
            }catch(OperationCanceledException){throw;}catch(Exception){}
            cancellation.ThrowIfCancellationRequested();if(stage!=null)stage(6);
            try{result.OptionalApps=OptionalAppInventory().Count(x=>x.State=="Removable");}catch(Exception){}
            cancellation.ThrowIfCancellationRequested();if(stage!=null)stage(7);
            dynamic session=null,search=null,found=null,updates=null;
            try{
                session=Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session",true));
                search=session.CreateUpdateSearcher();search.Online=false;
                found=search.Search("IsInstalled=0 and IsHidden=0");
                if((int)found.ResultCode==2){updates=found.Updates;result.CachedUpdates=(int)updates.Count;}
            }catch(Exception){}finally{Release((object)updates);Release((object)found);Release((object)search);Release((object)session);}
            cancellation.ThrowIfCancellationRequested();return result;
        }
        private static int? SecurityHealthCode(uint provider){
            try{int status;return WscGetSecurityProviderHealth(provider,out status)==0&&status>=0&&status<=3?(int?)status:null;}catch(Exception){return null;}
        }
    }
}
