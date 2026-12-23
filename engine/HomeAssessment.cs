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
    }

    public static partial class SystemEngine
    {
        // Each source is independent. Null denotes an unavailable result, including
        // a failed or incomplete provider query. A local WUA lookup never goes online.
        internal static HomeAssessment AssessHome(CancellationToken cancellation)
        {
            var result=new HomeAssessment();
            try{result.Windows=Query(Cim,"SELECT Caption,BuildNumber FROM Win32_OperatingSystem").Select(r=>Value(r["Caption"])+" • "+Value(r["BuildNumber"])).FirstOrDefault();}catch(Exception){}
            cancellation.ThrowIfCancellationRequested();
            try{
                var codes=Query(Cim,"SELECT ConfigManagerErrorCode FROM Win32_PnPEntity WHERE Present=True").Select(r=>r["ConfigManagerErrorCode"]==null?(int?)null:Convert.ToInt32(r["ConfigManagerErrorCode"])).ToArray();
                if(codes.Length>0&&codes.All(c=>c.HasValue)){result.DevicesWithProblems=codes.Count(c=>c!=0);result.MissingDrivers=codes.Count(c=>c==28);}
            }catch(Exception){}
            cancellation.ThrowIfCancellationRequested();
            try{result.StartupEntries=Query(Cim,"SELECT Name FROM Win32_StartupCommand").Count();}catch(Exception){}
            cancellation.ThrowIfCancellationRequested();
            try{
                var volumes=Query(Cim,"SELECT Size,FreeSpace FROM Win32_LogicalDisk WHERE DriveType=3").Select(r=>new{Size=r["Size"]==null?0UL:Convert.ToUInt64(r["Size"]),Free=r["FreeSpace"]==null?(ulong?)null:Convert.ToUInt64(r["FreeSpace"])}).ToArray();
                result.FixedVolumes=volumes.Length;
                if(volumes.All(v=>v.Size>0&&v.Free.HasValue&&v.Free.Value<=v.Size))result.LowSpaceVolumes=volumes.Count(v=>v.Free.Value/(double)v.Size<0.1);
            }catch(Exception){}
            cancellation.ThrowIfCancellationRequested();
            result.AntivirusHealth=SecurityHealthCode(4);result.FirewallHealth=SecurityHealthCode(1);
            cancellation.ThrowIfCancellationRequested();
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
