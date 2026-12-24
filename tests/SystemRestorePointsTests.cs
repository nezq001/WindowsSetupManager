using System;
using System.IO;
using System.Threading;
using Wsm;

internal static class SystemRestorePointsTests
{
    private sealed class Backend : IRestorePointBackend
    {
        internal Func<int,RestorePointInventory> Reader;
        internal Func<string,uint> Creator;
        internal Action BeforeSubmit;
        internal int Reads,Creates;
        public RestorePointInventory Read(CancellationToken cancellation){cancellation.ThrowIfCancellationRequested();return Reader(++Reads);}
        public uint Create(string description,CancellationToken cancellation,Action submitting){if(BeforeSubmit!=null)BeforeSubmit();cancellation.ThrowIfCancellationRequested();submitting();Creates++;return Creator(description);}
    }
    private static RestorePointInfo Point(uint id,string desc)
    {
        var now=DateTime.UtcNow;
        var raw=now.ToString("yyyyMMddHHmmss.ffffff",System.Globalization.CultureInfo.InvariantCulture)+"+000";
        return new RestorePointInfo{Sequence=id,Description=desc,CreatedUtc=SystemRestorePoints.ParseCreationTime(raw),
            RawCreationTime=raw,PointType=12,EventType=100};
    }
    private static RestorePointInventory Inventory(params RestorePointInfo[] points)
    {
        return new RestorePointInventory{ClientWindows=true,Administrator=true,Status=RestorePointInventoryStatus.Complete,
            Points=points,ObservedUtc=DateTime.UtcNow};
    }
    private static void Check(bool success,string name)
    {
        if(!success)throw new InvalidOperationException(name);
        Console.WriteLine("PASS restore points: "+name);
    }
    private static void Reject(Action action,string name)
    {
        try{action();}catch(InvalidOperationException){Check(true,name);return;}
        throw new InvalidOperationException("Accepted: "+name);
    }
    internal static void Run()
    {
        var inventory=Inventory(Point(1,"Existing"));
        var plan=SystemRestorePoints.Prepare(inventory);
        var other=SystemRestorePoints.Prepare(inventory);
        Check(plan.Description.StartsWith("Winquora restore point ")&&plan.Description.Length<64&&plan.Description!=other.Description,
            "fixed unique preview name");
        var backend=new Backend{Reader=count=>count==1?inventory:Inventory(inventory.Points[0],Point(2,plan.Description)),Creator=desc=>0};
        var result=SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None);
        Check(result.Status==RestorePointCreationStatus.Confirmed&&result.Point.Sequence==2&&result.ProviderCode==0&&backend.Creates==1&&backend.Reads==2,
            "success verified by new exact sequence and description");
        Check(SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None).Status==RestorePointCreationStatus.Rejected&&backend.Creates==1,
            "preview consumed once");
        var absent=Inventory();
        backend=new Backend{Reader=count=>absent,Creator=desc=>0};
        result=SystemRestorePoints.CreateCore(backend,SystemRestorePoints.Prepare(absent),CancellationToken.None);
        Check(result.Status==RestorePointCreationStatus.Unconfirmed&&result.RequestStarted&&backend.Creates==1,"success without new point unconfirmed");
        backend=new Backend{Reader=count=>absent,Creator=desc=>5};
        result=SystemRestorePoints.CreateCore(backend,SystemRestorePoints.Prepare(absent),CancellationToken.None);
        Check(result.Status==RestorePointCreationStatus.ProviderFailed&&result.ProviderCode==5&&backend.Creates==1&&backend.Reads==1,"provider error retained without retry");
        backend=new Backend{Reader=count=>absent,Creator=desc=>{throw new IOException("interrupted");}};
        result=SystemRestorePoints.CreateCore(backend,SystemRestorePoints.Prepare(absent),CancellationToken.None);
        Check(result.Status==RestorePointCreationStatus.Unconfirmed&&result.RequestStarted&&backend.Creates==1,"exception after submission is ambiguous");
        backend=new Backend{Reader=count=>inventory,Creator=desc=>0};
        result=SystemRestorePoints.CreateCore(backend,SystemRestorePoints.Prepare(absent),CancellationToken.None);
        Check(result.Status==RestorePointCreationStatus.Rejected&&backend.Creates==0,"changed inventory blocks request");
        var noAdmin=Inventory();noAdmin.Administrator=false;
        Reject(()=>SystemRestorePoints.Prepare(noAdmin),"nonadministrator preview refused");
        backend=new Backend{Reader=count=>noAdmin,Creator=desc=>0};
        Check(SystemRestorePoints.CreateCore(backend,SystemRestorePoints.Prepare(absent),CancellationToken.None).Status==RestorePointCreationStatus.Rejected&&backend.Creates==0,"administrator rechecked");
        var server=Inventory();server.ClientWindows=false;
        Reject(()=>SystemRestorePoints.Prepare(server),"non-client rejected");
        var partial=Inventory();partial.Status=RestorePointInventoryStatus.Partial;
        Reject(()=>SystemRestorePoints.Prepare(partial),"partial inventory refused");
        Reject(()=>SystemRestorePoints.Prepare(Inventory(Point(1,"A"),Point(1,"B"))),"duplicate identities refused");
        plan=SystemRestorePoints.Prepare(inventory);
        backend=new Backend{Reader=count=>count==1?inventory:Inventory(Point(1,plan.Description)),Creator=desc=>0};
        Check(SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None).Status==RestorePointCreationStatus.Unconfirmed,"existing sequence cannot verify new request");
        plan=SystemRestorePoints.Prepare(absent);
        backend=new Backend{Reader=count=>count==1?absent:Inventory(Point(2,plan.Description.ToLowerInvariant())),Creator=desc=>0};
        Check(SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None).Status==RestorePointCreationStatus.Unconfirmed,"exact case-sensitive description required");
        using(var cancellation=new CancellationTokenSource()){
            cancellation.Cancel();
            backend=new Backend{Reader=count=>absent,Creator=desc=>0};
            result=SystemRestorePoints.CreateCore(backend,SystemRestorePoints.Prepare(absent),cancellation.Token);
            Check(result.Status==RestorePointCreationStatus.Cancelled&&backend.Creates==0&&backend.Reads==0,"pre-cancellation no reads or creation");
        }
        using(var cancellation=new CancellationTokenSource()){
            backend=new Backend{Reader=count=>absent,Creator=desc=>{cancellation.Cancel();return 0;}};
            result=SystemRestorePoints.CreateCore(backend,SystemRestorePoints.Prepare(absent),cancellation.Token);
            Check(result.Status==RestorePointCreationStatus.Unconfirmed&&result.RequestStarted&&backend.Creates==1,"post-submission cancellation unconfirmed");
        }
        Check(SystemRestorePoints.ValidDescription(other.Description)&&
            !SystemRestorePoints.ValidDescription(other.Description.ToUpperInvariant())&&
            !SystemRestorePoints.ValidDescription(SystemRestorePoints.DescriptionPrefix+Guid.Empty.ToString("N"))&&
            !SystemRestorePoints.ValidDescription(other.Description+" ")&&
            !SystemRestorePoints.ValidDescription("arbitrary user description"),"only exact generated description accepted");
        plan=SystemRestorePoints.Prepare(absent);
        backend=new Backend{Reader=count=>count==1?absent:Inventory(Point(2,plan.Description),Point(3,plan.Description)),Creator=desc=>0};
        Check(SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None).Status==RestorePointCreationStatus.Unconfirmed,
            "ambiguous identical descriptions cannot verify creation");
        using(var cancellation=new CancellationTokenSource()){
            plan=SystemRestorePoints.Prepare(absent);
            backend=new Backend{Reader=count=>absent,Creator=desc=>0,BeforeSubmit=()=>cancellation.Cancel()};
            result=SystemRestorePoints.CreateCore(backend,plan,cancellation.Token);
            Check(result.Status==RestorePointCreationStatus.Cancelled&&!result.RequestStarted&&backend.Creates==0,
                "cancellation at native preflight prevents submission");
            Check(SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None).Status==RestorePointCreationStatus.Rejected,
                "cancelled approval cannot be reused");
        }
        var concurrentPlan=SystemRestorePoints.Prepare(absent);
        var concurrentBackend=new Backend{Reader=count=>absent,Creator=desc=>0};
        RestorePointCreationResult concurrent=null;
        backend=new Backend{Reader=count=>absent,Creator=desc=>{
            concurrent=SystemRestorePoints.CreateCore(concurrentBackend,concurrentPlan,CancellationToken.None);
            return 0;
        }};
        SystemRestorePoints.CreateCore(backend,SystemRestorePoints.Prepare(absent),CancellationToken.None);
        Check(concurrent!=null&&concurrent.Status==RestorePointCreationStatus.Rejected&&concurrentBackend.Reads==0&&concurrentBackend.Creates==0,
            "overlapping approved request rejected without native work");
        backend=new Backend{Reader=count=>absent,Creator=desc=>0,BeforeSubmit=()=>{throw new InvalidOperationException("Client permission check failed");}};
        result=SystemRestorePoints.CreateCore(backend,SystemRestorePoints.Prepare(absent),CancellationToken.None);
        Check(result.Status==RestorePointCreationStatus.Rejected&&!result.RequestStarted&&backend.Creates==0,
            "native preflight failure remains rejected before submission");
        var mutable=Inventory(Point(1,"Before"));
        plan=SystemRestorePoints.Prepare(mutable);
        mutable.Points[0].Description="After";
        backend=new Backend{Reader=count=>mutable,Creator=desc=>0};
        Check(SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None).Status==RestorePointCreationStatus.Rejected&&backend.Creates==0,
            "same sequence changed description blocks immutable preview");
        mutable=Inventory(Point(1,"Before"));plan=SystemRestorePoints.Prepare(mutable);
        mutable.Points[0].PointType=10;
        backend=new Backend{Reader=count=>mutable,Creator=desc=>0};
        Check(SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None).Status==RestorePointCreationStatus.Rejected&&backend.Creates==0,
            "same sequence changed numeric type blocks preview");
        var missing=Point(1,"Missing");missing.EventType=null;
        Reject(()=>SystemRestorePoints.Prepare(Inventory(missing)),"missing required event metadata blocks preview");
        plan=SystemRestorePoints.Prepare(absent);
        var wrongType=Point(2,plan.Description);wrongType.PointType=10;
        backend=new Backend{Reader=count=>count==1?absent:Inventory(wrongType),Creator=desc=>0};
        Check(SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None).Status==RestorePointCreationStatus.Unconfirmed,
            "new sequence and name with wrong type cannot verify");
        plan=SystemRestorePoints.Prepare(absent);
        var stale=Point(2,plan.Description);
        stale.RawCreationTime="20000101000000.000000+000";stale.CreatedUtc=SystemRestorePoints.ParseCreationTime(stale.RawCreationTime);
        backend=new Backend{Reader=count=>count==1?absent:Inventory(stale),Creator=desc=>0};
        Check(SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None).Status==RestorePointCreationStatus.Unconfirmed,
            "stale timestamp cannot verify newly requested point");
        plan=SystemRestorePoints.Prepare(absent);
        var completed=Point(2,plan.Description);completed.EventType=101;
        backend=new Backend{Reader=count=>count==1?absent:Inventory(completed),Creator=desc=>0};
        Check(SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None).Status==RestorePointCreationStatus.Confirmed,
            "documented completion event with exact new point confirms");
        plan=SystemRestorePoints.Prepare(absent);
        var elapsed=TimeSpan.Zero;
        backend=new Backend{Reader=count=>count<4?absent:Inventory(Point(2,plan.Description)),Creator=desc=>0};
        result=SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None,7,()=>elapsed,(duration,token)=>elapsed+=duration);
        Check(result.Status==RestorePointCreationStatus.Confirmed&&backend.Creates==1&&backend.Reads==4&&elapsed==TimeSpan.FromSeconds(4),
            "delayed read-only visibility verifies without retrying creation");
        elapsed=TimeSpan.Zero;
        backend=new Backend{Reader=count=>absent,Creator=desc=>0};
        result=SystemRestorePoints.CreateCore(backend,SystemRestorePoints.Prepare(absent),CancellationToken.None,7,()=>elapsed,(duration,token)=>elapsed+=duration);
        Check(result.Status==RestorePointCreationStatus.Unconfirmed&&backend.Creates==1&&backend.Reads==7&&elapsed==TimeSpan.FromSeconds(12),
            "absent point bounded by verification budget");
        elapsed=TimeSpan.Zero;plan=SystemRestorePoints.Prepare(absent);
        var late=Point(2,plan.Description);
        backend=new Backend{Reader=count=>count==1?absent:count==2?partial:Inventory(late),Creator=desc=>0};
        result=SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None,7,()=>elapsed,(duration,token)=>elapsed+=duration);
        Check(result.Status==RestorePointCreationStatus.Confirmed&&backend.Creates==1&&backend.Reads==3,"partial observation may recover");
        elapsed=TimeSpan.Zero;plan=SystemRestorePoints.Prepare(absent);
        var contradict=Point(2,plan.Description);contradict.PointType=10;
        backend=new Backend{Reader=count=>count==1?absent:Inventory(contradict),Creator=desc=>0};
        result=SystemRestorePoints.CreateCore(backend,plan,CancellationToken.None,7,()=>elapsed,(duration,token)=>elapsed+=duration);
        Check(result.Status==RestorePointCreationStatus.Unconfirmed&&backend.Creates==1&&backend.Reads==2&&result.Detail.Contains("type 10"),
            "contradictory complete exact-name point remains unconfirmed with precise evidence");
        using(var cancellation=new CancellationTokenSource()){
            elapsed=TimeSpan.Zero;
            backend=new Backend{Reader=count=>absent,Creator=desc=>0};
            result=SystemRestorePoints.CreateCore(backend,SystemRestorePoints.Prepare(absent),cancellation.Token,7,()=>elapsed,(duration,token)=>{
                cancellation.Cancel();token.ThrowIfCancellationRequested();
            });
            Check(result.Status==RestorePointCreationStatus.Unconfirmed&&result.RequestStarted&&backend.Creates==1&&backend.Reads==2,
                "cancel during read-only wait preserves submitted uncertainty");
        }
        var time=SystemRestorePoints.ParseCreationTime("20261224010203.123456+060");
        Check(time.HasValue&&time.Value.Kind==DateTimeKind.Utc&&time.Value.Ticks==new DateTime(2026,12,24,0,2,3,DateTimeKind.Utc).Ticks+1234560,
            "exact DMTF offset and microseconds");
        Check(!SystemRestorePoints.ParseCreationTime("20261224010203.******+060").HasValue&&
            !SystemRestorePoints.ParseCreationTime("20261324010203.123456+060").HasValue,"invalid WMI timestamps unavailable");
    }
}
