using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using Wsm;

internal static class CoreTests
{
    private static int count;
    private static void Check(bool ok,string name) {
        if(!ok) throw new Exception(name); count++; Console.WriteLine("PASS "+name);
    }
    private static void Reject<T>(Action action,string name) where T:Exception {
        try {action();} catch(T) {Check(true,name);return;} throw new Exception("Accepted: "+name);
    }
    public static void Main() {
        string id=Guid.NewGuid().ToString("N");
        string branch=@"Software\WSM-Tests\"+id;
        ProfileEngine.TestPrefix=branch+"\\";
        ProfileEngine.Data=Path.Combine(Path.GetTempPath(),"WSM-tests-"+id);
        var keys=new[]{"extensions","hidden"};
        var file=Path.Combine(ProfileEngine.Data,"profile.config");
        var keyPath=ProfileEngine.TestPrefix+@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
        try {
            Check(ProfileEngine.History(true)=="No changes recorded."&&ProfileEngine.UndoableKeys().Length==0&&!Directory.Exists(ProfileEngine.Data),"empty recovery history does not create a data directory");
            File.WriteAllText(ProfileEngine.Data,"fixture entry instead of directory");
            try{Reject<IOException>(()=>ProfileEngine.History(true),"invalid profile history root is unavailable rather than empty");}
            finally{File.Delete(ProfileEngine.Data);}
            Directory.CreateDirectory(ProfileEngine.Data);
            string historyLock=Path.Combine(ProfileEngine.Data,"operations.lock");
            Check(ProfileEngine.History(true)=="No changes recorded."&&ProfileEngine.UndoableKeys().Length==0&&!File.Exists(historyLock),"empty existing recovery folder does not create a lock");
            foreach(var preset in new[]{"Balanced","Gaming","Work","Developer"})
                Check(ProfileEngine.Preset(preset).Except(ProfileEngine.Keys).Count()==0,preset+" catalog");
            ProfileEngine.Export(file,keys); Check(ProfileEngine.Import(file).SequenceEqual(keys),"profile roundtrip");
            foreach(var bad in new[]{"{\"version\":2,\"settings\":[]}","{\"version\":1,\"settings\":[\"shell\"]}","{\"version\":1,\"settings\":[\"hidden\",\"hidden\"]}","{\"version\":1,\"settings\":[],\"command\":1}"}){
                File.WriteAllText(file,bad); Reject<InvalidDataException>(()=>ProfileEngine.Import(file),"reject invalid profile");
            }
            Reject<InvalidOperationException>(()=>ProfileEngine.Apply(keys,true),"apply requires preview");
            ProfileEngine.Preview(keys,true);
            using(var k=Registry.CurrentUser.CreateSubKey(keyPath)) k.SetValue("Hidden",2);
            Reject<InvalidOperationException>(()=>ProfileEngine.Apply(keys,true),"stale preview");
            ProfileEngine.Preview(keys,true); ProfileEngine.Apply(keys,true);
            Check(ProfileEngine.Current("extensions",true)=="0" && ProfileEngine.Current("hidden",true)=="1","apply and readback");
            File.Delete(historyLock);
            Check(ProfileEngine.UndoableKeys().Length==2&&ProfileEngine.History(true).Contains("applied")&&!File.Exists(historyLock),"legacy journal reads do not create a lock");
            ProfileEngine.Preview(keys,true); ProfileEngine.Apply(keys,true);
            Check(Directory.GetFiles(ProfileEngine.Data,"*.json").Length==1,"repeat apply is a no-op");
            using(var k=Registry.CurrentUser.OpenSubKey(keyPath,true)) k.SetValue("Hidden",3);
            Reject<IOException>(()=>ProfileEngine.Undo(true),"external edit preserved");
            using(var k=Registry.CurrentUser.OpenSubKey(keyPath,true)) k.SetValue("Hidden",1);
            ProfileEngine.UndoOne("hidden",true);
            Check(ProfileEngine.UndoableKeys().SequenceEqual(new[]{"extensions"}) && ProfileEngine.Current("extensions",true)=="0","individual rollback preserves sibling");
            ProfileEngine.Undo(true);
            Check(ProfileEngine.Current("hidden",true)=="2" && ProfileEngine.Current("extensions",true)=="Windows default","restore present and absent values");
            string log=Directory.GetFiles(ProfileEngine.Data,"*.json").Single();
            File.WriteAllText(log,File.ReadAllText(log).Replace("\"undone\"","\"pending\"").Replace("\"Restored\":true","\"Restored\":false"));
            using(var k=Registry.CurrentUser.OpenSubKey(keyPath,true)) k.SetValue("HideFileExt",0);
            ProfileEngine.Preview(keys,true);
            Reject<InvalidOperationException>(()=>ProfileEngine.Apply(keys,true),"pending transaction blocks apply");
            ProfileEngine.Undo(true);
            Check(ProfileEngine.Current("extensions",true)=="Windows default","recover interrupted transaction");
            using(var k=Registry.CurrentUser.OpenSubKey(keyPath,true)) k.SetValue("Hidden","text");
            Reject<InvalidDataException>(()=>ProfileEngine.Preview(keys,true),"registry type mismatch");
            var nowUtc=new DateTime(2026,12,24,10,0,0,DateTimeKind.Utc);
            Check(ReleaseSchedule.Key(true)=="LastBeta" && ReleaseSchedule.Key(false)=="LastStable","independent update channels");
            Check(ReleaseSchedule.Next(0,0,nowUtc)==null && ReleaseSchedule.Next(99,0,nowUtc)==null,"disabled or invalid interval");
            Check(ReleaseSchedule.Next(1,0,nowUtc)==nowUtc && ReleaseSchedule.Next(7,Int64.MaxValue,nowUtc)==nowUtc,"first check or clock moved back");
            Check(ReleaseSchedule.Next(1,nowUtc.AddDays(-1).Ticks,nowUtc)==nowUtc &&
                  ReleaseSchedule.Next(1,nowUtc.AddDays(-1).Ticks+1,nowUtc)==nowUtc.AddTicks(1),"exact daily boundary");
            Check(ReleaseSchedule.Next(7,nowUtc.AddDays(-2).Ticks,nowUtc)==nowUtc.AddDays(5) &&
                  ReleaseSchedule.Next(7,nowUtc.AddDays(-8).Ticks,nowUtc)==nowUtc,"weekly check interval");
            Check(ReleaseSchedule.Describe(false,0,0,nowUtc).Contains("выключена") &&
                  ReleaseSchedule.Describe(true,7,0,nowUtc).Contains("at startup"),"localized schedule summary");
            Check(ReleaseEngine.CompareStable("v10.0.0","2.99.99")>0 && ReleaseEngine.CompareStable("0.1.0+build.2","v0.1.0")==0,"stable SemVer precedence");
            Check(ReleaseEngine.CompareVersions("1.1.0","1.1.0-rc.9")>0 &&
                  ReleaseEngine.CompareVersions("1.1.0-rc.1","1.1.0-beta.10")>0 &&
                  ReleaseEngine.CompareVersions("1.1.0-beta.10","1.1.0-beta.2")>0,"update channel precedence");
            Reject<InvalidDataException>(()=>ReleaseEngine.RequireVersion("1.2.3/../setup"),"unsafe update path");
            Reject<InvalidDataException>(()=>ReleaseEngine.RequireVersion("1.2.3-beta.01"),"invalid preview counter");
            Reject<InvalidDataException>(()=>ReleaseEngine.CompareStable("01.2.3","0.1.0"),"malformed tag");
            Reject<InvalidDataException>(()=>ReleaseEngine.CompareStable("1.2.3-beta","0.1.0"),"prerelease on stable channel");
            const string stable=@"{""draft"":false,""prerelease"":false,""tag_name"":""v2.0.0""}";
            var requestTime=new DateTimeOffset(nowUtc);
            string resetAt=requestTime.AddMinutes(15).ToUnixTimeSeconds().ToString();
            Check(ReleaseEngine.AccessError(true,"0",resetAt,requestTime).Contains("local time") &&
                  ReleaseEngine.AccessError(false,"0",resetAt,requestTime).Contains("местному времени"),"show local GitHub quota reset");
            Check(ReleaseEngine.AccessError(true,"1",resetAt,requestTime).Contains("declined") &&
                  ReleaseEngine.AccessError(true,"0","bad",requestTime).Contains("declined") &&
                  ReleaseEngine.AccessError(true,"0","123",requestTime).Contains("declined") &&
                  ReleaseEngine.AccessError(true,"0",Int64.MaxValue.ToString(),requestTime).Contains("declined"),"avoid misleading quota reset");
            string updateTarget;
            Check(ReleaseEngine.SelectRelease(stable,true,false,out updateTarget).Contains("v2.0.0") &&
                updateTarget=="2.0.0","stable response offers canonical setup version");
            const string feed=@"[
                {""draft"":false,""prerelease"":true,""tag_name"":""v2.1.0-beta.10"",""body"":""old""},
                {""draft"":true,""prerelease"":false,""tag_name"":""v8.0.0""},
                {""draft"":false,""prerelease"":false,""tag_name"":""v9.0.0-rc.1""},
                {""draft"":false,""prerelease"":true,""tag_name"":""v2.1.0-rc.2"",""body"":""candidate notes""},
                {""draft"":false,""prerelease"":false,""tag_name"":""v2.0.0""}
            ]";
            Check(ReleaseEngine.SelectRelease(feed,true,true,out updateTarget).EndsWith("candidate notes") &&
                updateTarget=="2.1.0-rc.2","beta selects highest supported release and matching notes");
            Check(ReleaseEngine.SelectRelease("["+stable+"]",false,true,out updateTarget).Contains("2.0.0") &&
                updateTarget=="2.0.0","beta users also see stable updates");
            Reject<InvalidDataException>(()=>ReleaseEngine.SelectRelease("[{}]",true,true,out updateTarget),"missing release flags");
            Reject<InvalidDataException>(()=>ReleaseEngine.SelectRelease("[]",true,true,out updateTarget),"empty feed is not proof of latest version");
            Check(ReleaseEngine.DescribeRelease(stable,true).Contains("v2.0.0"),"stable release without notes");
            Reject<InvalidDataException>(()=>ReleaseEngine.DescribeRelease(stable.Replace("false","true"),false),"draft update rejected");
            Reject<InvalidDataException>(()=>ReleaseEngine.DescribeRelease("{}",true),"incomplete update rejected");
            SoftwareEngine.Export(file,new[]{"Git.Git"}); Check(SoftwareEngine.Import(file).Single()=="Git.Git","package set roundtrip");
            Reject<InvalidDataException>(()=>SoftwareEngine.Run(new[]{"unknown"},"install",true),"reject unknown package");
            Reject<ArgumentException>(()=>SystemEngine.Run("arbitrary",true),"unknown system command");
            Console.WriteLine("Passed "+count+" checks.");
            ProfileLibraryTests.Run();
            ProfileOptimizationTests.Run();
            GamingDiagnosticsTests.Run();
            DeveloperTests.Run();
            StartupManagerTests.Run();
            StartupFolderTests.Run();
            ExecutableTrustTests.Run();
            ScheduledStartupTasksTests.Run();
            OptionalAppTests.Run();
            ServiceManagerTests.Run();
            ServiceRuntimeTests.Run();
            ServiceEventDiagnosticsTests.Run();
            ServiceDependencyOverviewTests.Run();
            ServiceRecoveryReviewTests.Run();
            ServiceTriggerOverviewTests.Run();
            ServiceFailureOverviewTests.Run();
            StorageCleanupTests.Run();
            StorageVolumeTests.Run();
            StorageHealthTests.Run();
            StorageEventTests.Run();
            VolumeTrimDiagnosticsTests.Run();
            VolumeExtentDiagnosticsTests.Run();
            VolumeDirtyDiagnosticsTests.Run();
            LargeFileAnalyzerTests.Run();
            FileSystemCheckTests.Run();
            ComponentHealthDiagnosticsTests.Run();
            SystemFileVerificationTests.Run();
            RecoveryOverviewTests.Run();
            SystemRestorePointsTests.Run();
            DriverJournalTests.Run();
            UnifiedScanTests.Run();
            MixedDriverTests.Run();
            VendorSourcesTests.Run();
            var n=VendorDrivers.Match("NVIDIA GeForce RTX 4060",@"PCI\VEN_10DE&DEV_1234","Display",new[]{@"PCI\VEN_10DE&DEV_1234"});
            var amd=VendorDrivers.Match("AMD Radeon RX 7800 XT",@"PCI\VEN_1002&DEV_1234","Display",new[]{@"PCI\VEN_1002&DEV_1234"});
            var intel=VendorDrivers.Match("Intel Ethernet Controller I226-V",@"PCI\VEN_8086&DEV_1234","Net",new[]{@"PCI\VEN_8086&DEV_1234"});
            var rtl=VendorDrivers.Match("Realtek PCIe GbE",@"PCI\VEN_10EC&DEV_8168","Net",new[]{@"PCI\VEN_10EC&DEV_8168"});
            Check(n.Vendor=="NVIDIA" && amd.Vendor=="AMD" && intel.Download.EndsWith(".zip") && rtl.Page.Contains("584"),"vendor PCI mapping");
            Check(VendorDrivers.FindLink(n,"Windows 11 NVIDIA GeForce RTX 4060 url=/Windows/621.47/621.47-desktop-win10-win11-64bit-international-dch-whql.exe").StartsWith("https://us.download.nvidia.com"),"NVIDIA official link");
            Check(VendorDrivers.FindLink(amd,"https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-26.12.1-win11-b.exe")!=null,"AMD official link");
            Check(VendorDrivers.Official(new Uri("https://downloadmirror.intel.com/test"),"Intel") &&
                !VendorDrivers.Official(new Uri("https://example.org/test"),"Intel"),"vendor redirect boundary");
            string zipFile=Path.Combine(ProfileEngine.Data,"vendor.zip");
            using(var zip=System.IO.Compression.ZipFile.Open(zipFile,System.IO.Compression.ZipArchiveMode.Create)) {
                zip.CreateEntry("../outside.inf");
            }
            Reject<InvalidDataException>(()=>VendorDrivers.ExtractZip(zipFile,ProfileEngine.Data),"vendor archive rejects traversal");
            Check(VendorSignature.PublisherAllowed("NVIDIA","NVIDIA Corporation") && !VendorSignature.PublisherAllowed("NVIDIA","Realtek Semiconductor Corp."),"publisher restriction");
            var first=new DriverCandidate{Instance="PCI\\TEST-A",Inf="oem1.inf",CurrentInf="oem2.inf"};
            var second=new DriverCandidate{Instance="PCI\\TEST-B",Inf="oem3.inf",CurrentInf="oem4.inf"};
            string a=DriverTicket.Key(first), b=DriverTicket.Key(second);
            var plan=DriverBatch.Resolve(a+","+b,new[]{second,first});
            Check(plan.SequenceEqual(new[]{first,second}),"batch preserves selected order");
            Check(!DriverBatch.Valid(a+","+a) && !DriverBatch.Valid(a+",x") && !DriverBatch.Valid(String.Join(",",Enumerable.Repeat(a,21))),"batch rejects malformed duplicate and oversized request");
            var alternate=new DriverCandidate{Instance=first.Instance,Inf="oem5.inf"};
            Reject<InvalidOperationException>(()=>DriverBatch.Resolve(a+","+DriverTicket.Key(alternate),new[]{first,alternate}),"batch rejects two packages for same instance");
            Reject<InvalidOperationException>(()=>DriverBatch.Resolve(a+","+b,new[]{first}),"batch rejects expired selection");
            foreach(int stop in new[]{1,1223,3010}) {
                int executed=0;
                Check(DriverBatch.Execute(plan,c=>{executed++;return stop;})==stop && executed==1,"batch stops on "+stop);
            }
            int completed=0;
            Check(DriverBatch.Execute(plan,c=>{completed++;return 0;})==0 && completed==2,"batch completes in order");
            var events=new System.Collections.Generic.List<string>();
            Action<DriverCandidate> validate=c=>events.Add("validate:"+c.Instance);
            Action<DriverCandidate> verify=c=>events.Add("verify:"+c.Instance);
            Action<DriverCandidate[]> backup=items=>{
                Check(items.SequenceEqual(plan),"backup receives entire selected plan");
                events.Add("backup");
            };
            Func<DriverCandidate,int> apply=c=>{events.Add("apply:"+c.Instance);return 0;};
            Check(DriverBatch.ExecuteWithBackup(plan,validate,backup,verify,apply)==0 &&
                events.IndexOf("backup")>events.IndexOf("validate:"+second.Instance) &&
                events.IndexOf("verify:"+second.Instance)<events.IndexOf("apply:"+first.Instance) &&
                events.LastIndexOf("apply:"+first.Instance)<events.LastIndexOf("apply:"+second.Instance),"all backups verified before first binding");
            events.Clear();
            Reject<IOException>(()=>DriverBatch.ExecuteWithBackup(plan,validate,items=>{throw new IOException("Disk full");},verify,apply),"backup failure aborts plan");
            Check(!events.Any(e=>e.StartsWith("apply:")),"backup failure leaves all devices untouched");
            events.Clear();
            Reject<InvalidDataException>(()=>DriverBatch.ExecuteWithBackup(plan,validate,backup,c=>{
                if(c==second)throw new InvalidDataException("Backup changed");
            },apply),"second backup cannot be verified");
            Check(!events.Any(e=>e.StartsWith("apply:")),"failed second verification leaves first untouched");
            events.Clear();
            Reject<InvalidOperationException>(()=>DriverBatch.ExecuteWithBackup(plan,c=>{
                if(c==second && events.Contains("backup"))throw new InvalidOperationException("Stale device");
            },backup,verify,apply),"revalidation after backup detects stale second device");
            Check(!events.Any(e=>e.StartsWith("apply:")),"stale plan after backup prevents all binding");
            foreach(int stop in new[]{1,1223,3010}) {
                events.Clear();
                Check(DriverBatch.ExecuteWithBackup(plan,validate,backup,verify,c=>{events.Add("apply:"+c.Instance);return stop;})==stop &&
                    events.Count(e=>e.StartsWith("apply:"))==1 && events.Contains("verify:"+second.Instance),"backed-up batch stops on "+stop);
            }
            using(new DriverOperationLock())using(new DriverOperationLock())
                Check(true,"broker batch lock supports nested per-device journal lock on the same thread");
            Check(DriverTicket.CanStageClass("Display") && DriverTicket.CanStageClass("Net") && DriverTicket.CanStageClass("System") &&
                !DriverTicket.CanStageClass("Firmware") && !DriverTicket.CanStageClass("SCSIAdapter"),"expanded class allowlist");
            Check(DriverTicket.IsChipset(@"PCI\VEN_8086&DEV_1234",new[]{@"PCI\CC_0C0500"}) &&
                DriverTicket.IsChipset(@"PCI\VEN_1022&DEV_1234",new[]{@"PCI\CC_0780"}) &&
                !DriverTicket.IsChipset(@"PCI\VEN_8086&DEV_1234",new[]{@"PCI\CC_060400"}) &&
                !DriverTicket.IsChipset(@"ACPI\PNP0A08",new[]{@"PCI\CC_0C05"}),"chipset limits exclude bridges and ACPI");
        } finally {
            Registry.CurrentUser.DeleteSubKeyTree(branch,false);
            if(Directory.Exists(ProfileEngine.Data))Directory.Delete(ProfileEngine.Data,true);
        }
    }
}
