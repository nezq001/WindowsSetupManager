using System;
using System.IO;
using System.Linq;
using Wsm;

internal static class DeveloperTests
{
    private static void Check(bool ok,string name) {
        if(!ok)throw new InvalidOperationException("Developer environment: "+name);
        Console.WriteLine("PASS developer environment: "+name);
    }

    private static void TestSoftwareHistory()
    {
        string dir=Path.Combine(ProfileEngine.Data,"software-test-"+Guid.NewGuid().ToString("N"));
        string log=Path.Combine(dir,"winget-v1.tsv");
        try {
            Check(PackageHistory.Report(dir,true).Contains("No package") && !Directory.Exists(dir),"empty history is read-only");
            using(var stop=new System.Threading.CancellationTokenSource()){
                int attempts=0,progress=0;
                string stopped=SoftwareEngine.RunPackages(new[]{"Git.Git","7zip.7zip"},"install",true,dir,
                    (pkg,op,en)=>{attempts++;stop.Cancel();return 0;},stop.Token,
                    (index,id)=>{if(index==0 && id=="Git.Git")progress++;});
                Check(progress==1 && attempts==1 && stopped.Contains("Not attempted: 7zip.7zip") &&
                    !PackageHistory.Report(dir,true).Contains("7zip"),"stop after current package without phantom history");
                File.Delete(log);
            }
            int calls=0;
            string report=SoftwareEngine.RunPackages(new[]{"Git.Git","7zip.7zip","Mozilla.Firefox"},"upgrade",true,dir,
                (pkg,op,en)=>++calls==1?0:-1);
            string history=PackageHistory.Report(dir,true);
            Check(calls==2 && report.Contains("Not attempted: Mozilla.Firefox") && !history.Contains("Firefox") &&
                history.Contains("0xFFFFFFFF") && history.Contains("0x00000000") &&
                history.IndexOf("7zip.7zip")<history.IndexOf("Git.Git"),"WinGet batch preserves prior success and stops on nonzero exit");
            SoftwareEngine.RunPackages(new[]{"Git.Git"},"uninstall",false,dir,
                (pkg,op,en)=>{throw new IOException("private diagnostic");});
            Check(PackageHistory.Report(dir,false).Contains("Удаление") && PackageHistory.Report(dir,false).Contains("Нет кода") &&
                !File.ReadAllText(log).Contains("private diagnostic"),"WinGet history omits raw errors");
            string first=File.ReadAllLines(log).Last();
            File.WriteAllText(log,String.Join("\n",Enumerable.Repeat(first,PackageHistory.Limit))+"\n");
            Check(PackageHistory.Record(dir,"install","Mozilla.Firefox",0) &&
                File.ReadAllLines(log).Length==PackageHistory.Limit && File.ReadAllLines(log)[0].Contains("Firefox"),"WinGet history bounded and newest first");
            File.WriteAllText(log,"broken");
            report=SoftwareEngine.RunPackages(new[]{"Git.Git"},"install",true,dir,(pkg,op,en)=>0);
            Check(report.Contains("0x00000000") && report.Contains("history not saved") &&
                File.ReadAllText(log)=="broken" && PackageHistory.Report(dir,true).Contains("Cannot read"),"history failures do not change WinGet results or overwrite corrupt records");
        } finally {
            if(File.Exists(log))File.Delete(log);
            if(File.Exists(log+".lock"))File.Delete(log+".lock");
            if(Directory.Exists(dir))Directory.Delete(dir);
        }
    }

    internal static void Run()
    {
        TestSoftwareHistory();
        var basics=SoftwareEngine.DeveloperPreset();
        var optional=new[]{"Python.Python.3.14","OpenJS.NodeJS.LTS","Rustlang.Rustup","Microsoft.VisualStudio.2022.BuildTools"};
        Check(basics.Length==4 && basics.Contains("Microsoft.WindowsTerminal") && basics.Contains("Microsoft.PowerShell"),"basic developer selection");
        Check(!optional.Intersect(basics).Any() && optional.Concat(basics).All(id=>SoftwareEngine.Ids.Contains(id)),"optional runtimes and Build Tools stay individually selectable");
        Check(optional.All(id=>SoftwareEngine.Category(id,true).Contains("optional") && !String.IsNullOrEmpty(SoftwareEngine.Detail(id,false))),"localized developer catalog details");
        Check(SoftwareEngine.Label("OpenJS.NodeJS.LTS",true)=="Node.js LTS","friendly package name");
        string file=Path.Combine(Path.GetTempPath(),"WSM-dev-profile-"+Guid.NewGuid().ToString("N")+".json");
        try {
            var selected=basics.Concat(optional).ToArray();
            SoftwareEngine.Export(file,selected);
            Check(SoftwareEngine.Import(file).SequenceEqual(selected),"developer package set roundtrip");
            File.WriteAllText(file,"{\"version\":1,\"packages\":[\"Microsoft.PowerShell --override cmd.exe\"]}");
            bool rejected=false;
            try { SoftwareEngine.Import(file); } catch(InvalidDataException) { rejected=true; }
            Check(rejected,"injected package arguments rejected");
        } finally { if(File.Exists(file))File.Delete(file); }
        Check(DeveloperEnvironment.FeatureState(1,true)=="Enabled" && DeveloperEnvironment.FeatureState(2,true)=="Disabled" &&
            DeveloperEnvironment.FeatureState(3,true)=="Absent" && DeveloperEnvironment.FeatureState(4,true)=="Unavailable" &&
            DeveloperEnvironment.FeatureState(null,true)=="Unavailable","optional feature states are distinct");
        Check(DeveloperEnvironment.HomeSku(101) && DeveloperEnvironment.HomeSku(100) && !DeveloperEnvironment.HomeSku(48) && !DeveloperEnvironment.HomeSku(null),"Home edition distinction");
        bool incomplete;
        var entries=DeveloperEnvironment.LocalPathEntries(@"C:\Tools;C:\Tools\;c:\tools;\\server\share;relative;C:relative;C:\Other\..\OtherTools;C:\bad:stream",out incomplete);
        Check(incomplete && entries.Length==2 && entries.Contains(@"C:\Tools",StringComparer.OrdinalIgnoreCase) && entries.Contains(@"C:\OtherTools",StringComparer.OrdinalIgnoreCase),"PATH rejects relative, network and alternate streams and deduplicates");
        Check(DeveloperEnvironment.PathState(DeveloperEnvironment.PathCommandState.AliasOrLink,true).Contains("link") &&
            DeveloperEnvironment.PathState(DeveloperEnvironment.PathCommandState.Incomplete,true).Contains("inspected directories"),"PATH status avoids claiming an unverified runtime is absent");
    }
}
