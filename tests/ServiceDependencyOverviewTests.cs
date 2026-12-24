using System;
using System.Linq;
using Wsm;

internal static class ServiceDependencyOverviewTests
{
    private static readonly DateTime Stamp=new DateTime(2026,2,3,14,25,40,DateTimeKind.Utc);

    private static ServiceEntry Entry(string name,string[] prerequisites=null,string[] dependents=null)
    {
        return new ServiceEntry{
            Name=name,DisplayName="Display "+name,State="Running",Dependents=dependents??new string[0],
            Configuration=new ServiceSnapshot{Name=name,DisplayName="Display "+name,Dependencies=prerequisites??new string[0],
                Mode=ServiceStartupMode.Manual,LoadGroup="",BinaryPath=@"C:\Owner\Private\fixture.exe",Account="PRIVATE_FIXTURE_ACCOUNT"}
        };
    }
    private static void Check(bool value,string name)
    {
        if(!value)throw new InvalidOperationException(name);
        Console.WriteLine("PASS service dependency overview: "+name);
    }
    private static ServiceDependencyLink Link(ServiceDependencyDirectionResult direction,string source,string target)
    {
        return direction.Links.Single(link=>link.SourceName==source&&link.TargetName==target);
    }

    internal static void Run()
    {
        var a=Entry("A",new[]{"b","C","+Network Group","Ghost","Dup","Gone"},new[]{"X","Y"});
        var b=Entry("B",new[]{"D"});
        b.Configuration.Mode=ServiceStartupMode.Automatic;b.Configuration.Delayed=true;b.Configuration.LoadGroup="GroupB";
        var c=Entry("C",new[]{"D"});
        var d=Entry("D",new[]{"E"});
        var e=Entry("E");e.State="Stopped";e.Configuration.Mode=ServiceStartupMode.Disabled;
        var x=Entry("X",dependents:new[]{"Z"});
        var y=Entry("Y",dependents:new[]{"Z"});
        var z=Entry("Z");
        // Deliberately contradictory opposite-direction observations: the
        // overview must use each captured SCM list, without inferring edges.
        x.Configuration.Dependencies=new[]{"Unrelated"};
        b.Dependents=new[]{"Other"};
        var gone=Entry("Gone");gone.State="Missing";gone.Configuration=null;gone.Dependents=null;
        var inventory=new[]{a,b,c,d,e,x,y,z,Entry("Dup"),Entry("dup"),gone};
        var result=ServiceDependencyOverview.Build("a",inventory,Stamp);
        Check(result.RootKind==ServiceDependencyReferenceKind.Service&&result.SelectedName=="A"&&
            result.Root.Name=="A"&&result.InventoryCompletedUtc==Stamp&&result.InventoryRows==inventory.Length,
            "selected name resolves to actual canonical identity and captured completion time");
        Check(result.Prerequisites.DirectLinksAvailable&&result.Dependents.DirectLinksAvailable&&
            result.Prerequisites.Links.Count(link=>link.Depth==1)==6&&result.Dependents.Links.Count(link=>link.Depth==1)==2,
            "recorded prerequisite and dependent lists stay in separate directions");
        Check(result.Prerequisites.Links.Take(6).All(link=>link.Depth==1)&&
            result.Prerequisites.Links.Skip(6).All(link=>link.Depth>1),
            "all direct links precede transitive traversal");
        Check(Link(result.Prerequisites,"A","B").Reference=="b"&&Link(result.Prerequisites,"A","B").Target.Name=="B",
            "case-insensitive canonical lookup preserves original reference and exact inventory name");
        Check(Link(result.Prerequisites,"A","B").Target.StartupMode==ServiceStartupMode.Automatic&&
            Link(result.Prerequisites,"A","B").Target.Delayed&&Link(result.Prerequisites,"A","B").Target.LoadOrderGroup=="GroupB"&&
            Link(result.Prerequisites,"D","E").Target.State=="Stopped"&&
            Link(result.Prerequisites,"D","E").Target.StartupMode==ServiceStartupMode.Disabled,
            "runtime state, startup mode, delayed automatic and load-order membership captured where available");
        Check(Link(result.Prerequisites,"A","+Network Group").Kind==ServiceDependencyReferenceKind.LoadOrderGroup&&
            Link(result.Prerequisites,"A","+Network Group").Target==null,
            "load-order group is explicitly unresolved as a group");
        Check(Link(result.Prerequisites,"A","Ghost").Kind==ServiceDependencyReferenceKind.Missing&&
            Link(result.Prerequisites,"A","Gone").Kind==ServiceDependencyReferenceKind.Missing,
            "missing reference and journal-only missing service remain unresolved");
        Check(Link(result.Prerequisites,"A","Dup").Kind==ServiceDependencyReferenceKind.Ambiguous&&
            Link(result.Prerequisites,"A","Dup").DuplicateIdentities==2&&Link(result.Prerequisites,"A","Dup").Target==null,
            "duplicate canonical names are ambiguous regardless of case");
        Check(Link(result.Prerequisites,"C","D").SharedLink&&!Link(result.Prerequisites,"B","D").SharedLink&&
            result.Prerequisites.Links.Count(link=>link.SourceName=="D"&&link.TargetName=="E")==1&&
            !result.Prerequisites.Links.Any(link=>link.InObservedCycle),
            "diamond shared link appears without re-expansion or false cycle");
        Check(result.Prerequisites.InspectedNodes==5&&result.Dependents.InspectedNodes==4&&
            Link(result.Dependents,"Y","Z").SharedLink&&!result.Dependents.Links.Any(link=>link.InObservedCycle),
            "direction-specific node counts and independent dependent diamond");
        Check(!result.Dependents.Links.Any(link=>link.TargetName=="B"||link.TargetName=="C")&&
            !result.Prerequisites.Links.Any(link=>link.TargetName=="Other"||link.TargetName=="Unrelated"),
            "captured direction is used without inferring inverse relationships");
        string report=ServiceDependencyOverview.Report(result,true);
        Check(report.Contains("Inventory completed (UTC)")&&report.Contains("sequential Windows observations")&&
            report.Contains("current preflight")&&report.Contains("A depends on B")&&report.Contains("X depends on A")&&
            report.Contains("Automatic (delayed)")&&report.Contains("Load-order group: GroupB")&&
            report.Contains("Load-order group reference")&&report.Contains("Ambiguous canonical name")&&report.Contains("Shared link"),
            "bilingual report describes direction, state, ambiguity, shared links and snapshot limits");
        Check(!report.Contains(@"C:\Owner")&&!report.Contains("PRIVATE_FIXTURE_ACCOUNT"),
            "dependency report contains relationship metadata and no service binary or account details");
        var russian=ServiceDependencyOverview.Report(result,false);
        Check(russian.Contains("Сведения о зависимостях")&&russian.Contains("Группа загрузки")&&russian.Contains("зависит от"),
            "Russian dependency report labels");
        Check(a.Configuration.Dependencies.Length==6&&b.Dependents.SequenceEqual(new[]{"Other"}),
            "pure graph leaves the captured inventory untouched");

        var cyclic=new[]{
            Entry("A",new[]{"B","C"}),
            Entry("B",new[]{"C"}),
            Entry("C",new[]{"B"})
        };
        result=ServiceDependencyOverview.Build("A",cyclic,Stamp);
        Check(Link(result.Prerequisites,"B","C").SharedLink&&Link(result.Prerequisites,"C","B").SharedLink&&
            Link(result.Prerequisites,"B","C").InObservedCycle&&Link(result.Prerequisites,"C","B").InObservedCycle&&
            !Link(result.Prerequisites,"A","B").InObservedCycle&&!Link(result.Prerequisites,"A","C").InObservedCycle,
            "cycle across shared branches is detected without labeling incoming links cyclic");
        result=ServiceDependencyOverview.Build("A",new[]{Entry("A",new[]{"A"},new[]{"A"})},Stamp);
        Check(result.Prerequisites.Links.Single().InObservedCycle&&result.Dependents.Links.Single().InObservedCycle&&
            result.Prerequisites.InspectedNodes==1&&result.Dependents.InspectedNodes==1,
            "self-cycles are reported in both directions with bounded traversal");
        result=ServiceDependencyOverview.Build("A",new[]{Entry("A",dependents:new[]{"B"}),Entry("B",dependents:new[]{"C"}),
            Entry("C",dependents:new[]{"A"})},Stamp);
        Check(result.Dependents.Links.Length==3&&result.Dependents.Links.All(link=>link.InObservedCycle)&&
            result.Prerequisites.Links.Length==0,"dependent cycle remains isolated from prerequisite direction");

        var unavailable=Entry("Unknown");unavailable.Configuration=null;unavailable.Dependents=null;unavailable.State=null;
        var mismatch=Entry("Mismatched",new[]{"NeverRead"});mismatch.Configuration.Name="DifferentIdentity";
        result=ServiceDependencyOverview.Build("A",new[]{Entry("A",new[]{"Unknown","Mismatched"},new[]{"Unknown"}),
            unavailable,mismatch,Entry("NeverRead")},Stamp);
        Check(Link(result.Prerequisites,"A","Unknown").FurtherLinksUnavailable&&
            Link(result.Prerequisites,"A","Unknown").Target.StartupMode==null&&
            Link(result.Dependents,"A","Unknown").FurtherLinksUnavailable&&
            Link(result.Prerequisites,"A","Mismatched").FurtherLinksUnavailable&&
            !result.Prerequisites.Links.Any(link=>link.TargetName=="NeverRead"),
            "unavailable or mismatched service metadata does not create inferred transitive links");
        result=ServiceDependencyOverview.Build("Unknown",new[]{unavailable},Stamp);
        Check(result.RootKind==ServiceDependencyReferenceKind.Service&&!result.Prerequisites.DirectLinksAvailable&&
            !result.Dependents.DirectLinksAvailable&&result.Root.StartupMode==null,
            "present service with unavailable direct lists differs from known empty lists");
        result=ServiceDependencyOverview.Build("Empty",new[]{Entry("Empty")},Stamp);
        Check(result.Prerequisites.DirectLinksAvailable&&result.Dependents.DirectLinksAvailable&&
            result.Prerequisites.Links.Length==0&&result.Dependents.Links.Length==0,
            "known empty direct lists are shown as recorded empty");
        result=ServiceDependencyOverview.Build("Gone",new[]{gone},Stamp);
        Check(result.RootKind==ServiceDependencyReferenceKind.Missing&&result.Root==null&&
            !result.Prerequisites.DirectLinksAvailable&&!result.Dependents.DirectLinksAvailable,
            "journal-only missing selected service does not fabricate a graph");
        result=ServiceDependencyOverview.Build("A",new[]{Entry("A"),Entry("a")},Stamp);
        Check(result.RootKind==ServiceDependencyReferenceKind.Ambiguous&&result.RootDuplicateIdentities==2&&
            result.Prerequisites.Links.Length==0&&result.Dependents.Links.Length==0,
            "ambiguous selected canonical identity prevents arbitrary graph selection");
        result=ServiceDependencyOverview.Build("Absent",new[]{Entry("A")},Stamp);
        Check(result.RootKind==ServiceDependencyReferenceKind.Missing&&result.Root==null,"selected identity absent from capture");
        result=ServiceDependencyOverview.Build("A",new[]{Entry("A",new[]{"B","b","B",null,"","+",@"bad/path"}),
            Entry("B"),null,Entry("")},Stamp);
        Check(result.InvalidInventoryRows==2&&result.Prerequisites.ExaminedReferences==7&&
            result.Prerequisites.DuplicateReferences==2&&result.Prerequisites.Links.Count(link=>link.Kind==ServiceDependencyReferenceKind.Invalid)==4,
            "duplicate references bounded and malformed inventory/link values explicit");

        var chain=new[]{Entry("A",new[]{"B"}),Entry("B",new[]{"C"}),Entry("C",new[]{"D"}),Entry("D")};
        result=ServiceDependencyOverview.BuildCore("A",chain,Stamp,new ServiceDependencyLimits{MaxDepth=2,MaxNodes=20,MaxEdges=20});
        Check(result.Prerequisites.DepthLimitReached&&result.Prerequisites.Links.Length==2&&
            Link(result.Prerequisites,"B","C").DepthLimited&&result.Prerequisites.InspectedNodes==3&&
            !result.Prerequisites.Links.Any(link=>link.TargetName=="D"),
            "depth cap exposes reached boundary without traversing further");
        var shortest=new[]{Entry("A",new[]{"B","D"}),Entry("B",new[]{"C"}),Entry("C",new[]{"D"}),
            Entry("D",new[]{"E"}),Entry("E")};
        result=ServiceDependencyOverview.BuildCore("A",shortest,Stamp,new ServiceDependencyLimits{MaxDepth=2,MaxNodes=20,MaxEdges=20});
        Check(result.Prerequisites.Links.Take(2).All(link=>link.Depth==1)&&Link(result.Prerequisites,"D","E").Depth==2&&
            Link(result.Prerequisites,"B","C").DepthLimited,
            "breadth-first traversal preserves shorter direct path within depth bound");
        result=ServiceDependencyOverview.BuildCore("A",new[]{Entry("A",new[]{"B","C","D"}),Entry("B",new[]{"A"}),
            Entry("C"),Entry("D")},Stamp,new ServiceDependencyLimits{MaxDepth=5,MaxNodes=2,MaxEdges=10});
        Check(result.Prerequisites.NodeLimitReached&&result.Prerequisites.InspectedNodes==2&&
            result.Prerequisites.Links.Count(link=>link.Kind==ServiceDependencyReferenceKind.NodeLimit)==2&&
            result.Prerequisites.Links.Where(link=>link.Kind==ServiceDependencyReferenceKind.NodeLimit).All(link=>link.Target==null)&&
            Link(result.Prerequisites,"B","A").InObservedCycle,
            "node bound retains reference-only links and existing observed cycle");
        result=ServiceDependencyOverview.BuildCore("A",new[]{Entry("A",new[]{"B","b","C"},new[]{"X","Y"}),
            Entry("B"),Entry("C"),Entry("X"),Entry("Y")},Stamp,new ServiceDependencyLimits{MaxDepth=5,MaxNodes=10,MaxEdges=2});
        Check(result.Prerequisites.EdgeLimitReached&&result.Prerequisites.ExaminedReferences==2&&
            result.Prerequisites.Links.Length==1&&result.Prerequisites.DuplicateReferences==1&&
            result.Dependents.Links.Length==2&&!result.Dependents.EdgeLimitReached,
            "reference cap includes duplicate inputs and remains independent per direction");
        report=ServiceDependencyOverview.Report(result,true);
        Check(report.Contains("Reference limit reached")&&report.Contains("Duplicate references")&&report.Contains("Limits per direction"),
            "limited dependency reports disclose traversal boundaries");
    }
}
