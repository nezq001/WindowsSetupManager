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

    internal static void Run()
    {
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
