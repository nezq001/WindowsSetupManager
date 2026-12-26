using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using Wsm;

internal static class ProfileOptimizationTests
{
    private sealed class FakePlatform : IProfilePlatform
    {
        internal Guid Active = new Guid("10000000-2000-3000-4000-500000000001");
        internal readonly HashSet<Guid> Plans=new HashSet<Guid>{WindowsProfilePlatform.Balanced,WindowsProfilePlatform.HighPerformance};
        internal readonly Dictionary<VisualSetting,bool> Visual=Enum.GetValues(typeof(VisualSetting)).Cast<VisualSetting>().ToDictionary(k=>k,k=>true);
        internal readonly List<string> Writes=new List<string>();
        internal bool FailAfterPowerWrite, IgnoreShortcutWrite;
        internal int Sticky=0x1ff;
        public int ReadStickyKeys(){return Sticky;}
        public void WriteStickyKeys(int flags){Writes.Add("sticky");if(!IgnoreShortcutWrite)Sticky=flags;}
        internal FakePlatform(){Plans.Add(Active);}
        public bool ReadVisual(VisualSetting setting){return Visual[setting];}
        public void WriteVisual(VisualSetting setting,bool value){Writes.Add("visual:"+setting);Visual[setting]=value;}
        public Guid ActivePowerPlan(){return Active;}
        public void RequirePowerPlan(Guid id){if(!Plans.Contains(id))throw new InvalidOperationException("Unavailable power plan fixture.");}
        public string PowerPlanName(Guid id){return "Scheme "+id.ToString("D");}
        public void SetPowerPlan(Guid id){RequirePowerPlan(id);Writes.Add("power:"+id.ToString("D"));Active=id;if(FailAfterPowerWrite)throw new IOException("Interrupted power operation fixture.");}
    }

    private static void Check(bool condition,string name)
    {
        if(!condition)throw new Exception("Profile optimization: "+name);
        Console.WriteLine("PASS profile optimization: "+name);
    }
    private static void Reject<T>(Action action,string name) where T:Exception
    {
        try{action();}catch(T){Check(true,name);return;}
        throw new Exception("Accepted: "+name);
    }
    private static int? Raw(string path,string name)
    {
        using(var key=Registry.CurrentUser.OpenSubKey(ProfileEngine.TestPrefix+path))return key==null?null:key.GetValue(name) as int?;
    }

    internal static void Run()
    {
        string id=Guid.NewGuid().ToString("N"),branch=@"Software\WSM-Optimization-Tests\"+id;
        string previousPrefix=ProfileEngine.TestPrefix,previousData=ProfileEngine.Data;
        var previousPlatform=ProfileEngine.PlatformOverride;
        string root=Path.Combine(Path.GetTempPath(),"WSM-Optimization-Tests-"+id);
        Directory.CreateDirectory(root);
        var fake=new FakePlatform();Guid custom=fake.Active;
        ProfileEngine.TestPrefix=branch+"\\";ProfileEngine.Data=root;ProfileEngine.PlatformOverride=fake;
        const string gameBar=@"Software\Microsoft\GameBar";
        try {
            foreach(var preset in new[]{"Gaming","Work","Developer","Balanced"})ProfileEngine.ValidateSelection(ProfileEngine.Preset(preset));
            Check(ProfileEngine.Preset("Gaming").Contains("game-mode")&&ProfileEngine.Preset("Gaming").Contains("power-performance"),"Gaming preset includes Game Mode and existing plan");
            Check(ProfileEngine.Preset("Balanced").Contains("language-list-off")&&ProfileEngine.Category("app-launch-tracking-off",true)=="Privacy","documented privacy preferences categorized");
            Reject<InvalidDataException>(()=>ProfileEngine.ValidateSelection(new[]{"power-balanced","power-performance"}),"conflicting power plans rejected");
            Check(ProfileEngine.ConflictGroup("power-balanced")==ProfileEngine.ConflictGroup("power-performance")&&ProfileEngine.ConflictGroup("game-mode")==null,"selection conflict group");
            string config=Path.Combine(root,"profile.config");string[] keys={"game-mode","animations-off","power-performance"};
            ProfileEngine.Export(config,keys);
            Check(ProfileEngine.Import(config).SequenceEqual(keys),"portable v1 profile supports new fixed IDs");
            File.WriteAllText(config,"{\"version\":1,\"settings\":[\"power-performance\",\"power-balanced\"]}");
            Reject<InvalidDataException>(()=>ProfileEngine.Import(config),"conflicting imported profile rejected");
            Reject<InvalidOperationException>(()=>ProfileEngine.Current("power-saver",true),"missing power plan unavailable");
            Reject<InvalidOperationException>(()=>ProfileEngine.Preview(new[]{"game-mode","power-saver"},true),"unavailable plan blocks preview");
            Check(fake.Writes.Count==0&&!Raw(gameBar,"AutoGameModeEnabled").HasValue,"preview is read only");
            Check(ProfileEngine.Preview(keys,true).Contains(custom.ToString("D")),"preview includes exact original custom scheme");
            fake.Active=WindowsProfilePlatform.Balanced;
            Reject<InvalidOperationException>(()=>ProfileEngine.Apply(keys,true),"changed power scheme invalidates whole preview");
            Check(fake.Writes.Count==0&&!Raw(gameBar,"AutoGameModeEnabled").HasValue,"stale preview leaves all settings untouched");
            fake.Active=custom;
            ProfileEngine.Preview(keys,true);ProfileEngine.Apply(keys,true);
            Check(Raw(gameBar,"AutoGameModeEnabled")==1&&!fake.Visual[VisualSetting.ClientAnimation]&&fake.Active==WindowsProfilePlatform.HighPerformance,"mixed registry, visual and power application");
            string firstLog=Directory.GetFiles(root,"*.json").Single();string json=File.ReadAllText(firstLog);
            Check(json.Contains("\"Version\":2")&&json.Contains(custom.ToString("D"))&&ProfileEngine.History(true).Contains(custom.ToString("D")),"v2 journal records and displays original plan UUID");
            fake.Active=WindowsProfilePlatform.Balanced;
            Reject<IOException>(()=>ProfileEngine.Undo(true),"external power scheme changes stop all rollback");
            Check(Raw(gameBar,"AutoGameModeEnabled")==1&&!fake.Visual[VisualSetting.ClientAnimation],"conflicted restore leaves sibling settings untouched");
            fake.Active=WindowsProfilePlatform.HighPerformance;
            fake.Plans.Remove(custom);
            Reject<InvalidOperationException>(()=>ProfileEngine.Undo(true),"missing original custom scheme blocks restore");
            Check(!fake.Visual[VisualSetting.ClientAnimation]&&Raw(gameBar,"AutoGameModeEnabled")==1,"missing original refuses partial rollback");
            fake.Plans.Add(custom);
            ProfileEngine.UndoOne("power-performance",true);
            Check(fake.Active==custom&&Raw(gameBar,"AutoGameModeEnabled")==1&&ProfileEngine.UndoableKeys().Length==2,"individual power restoration preserves sibling operations");
            ProfileEngine.Undo(true);
            Check(fake.Visual[VisualSetting.ClientAnimation]&&fake.Active==custom&&!Raw(gameBar,"AutoGameModeEnabled").HasValue,"restore original visual, plan and missing registry value");

            ProfileEngine.Preview(keys,true);fake.FailAfterPowerWrite=true;
            Reject<IOException>(()=>ProfileEngine.Apply(keys,true),"interrupted native operation persists pending journal");
            fake.FailAfterPowerWrite=false;
            Check(fake.Active==WindowsProfilePlatform.HighPerformance&&ProfileEngine.UndoableKeys().Length==keys.Length,"all original values recorded before interrupted write");
            ProfileEngine.Preview(keys,true);
            Reject<InvalidOperationException>(()=>ProfileEngine.Apply(keys,true),"pending mixed journal blocks new changes");
            ProfileEngine.Undo(true);
            Check(fake.Active==custom&&fake.Visual[VisualSetting.ClientAnimation]&&!Raw(gameBar,"AutoGameModeEnabled").HasValue,"recover pending operation including power write");

            const string explorer=@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
            using(var pref=Registry.CurrentUser.CreateSubKey(ProfileEngine.TestPrefix+explorer))pref.SetValue("HideFileExt",0,RegistryValueKind.DWord);
            string legacy=Path.Combine(root,"000000000000000003.json");
            File.WriteAllText(legacy,"{\"CreatedUtc\":\"fixture\",\"Version\":1,\"State\":\"applied\",\"Changes\":[{\"Id\":\"extensions\",\"Before\":1,\"Restored\":false}]}");
            ProfileEngine.Undo(true);
            Check(Raw(explorer,"HideFileExt")==1,"restore legacy v1 registry transaction");

            using(var policy=Registry.CurrentUser.CreateSubKey(ProfileEngine.TestPrefix+@"SOFTWARE\Policies\Microsoft\Windows\AdvertisingInfo"))policy.SetValue("DisabledByGroupPolicy",1,RegistryValueKind.DWord);
            Reject<InvalidOperationException>(()=>ProfileEngine.Preview(new[]{"advertising"},true),"managed preference cannot be overridden");
            ProfileEngine.Preview(new[]{"language-list-off","app-launch-tracking-off","start-tips-off"},true);ProfileEngine.Apply(new[]{"language-list-off","app-launch-tracking-off","start-tips-off"},true);
            Check(Raw(@"Control Panel\International\User Profile","HttpAcceptLanguageOptOut")==1&&Raw(explorer,"Start_TrackProgs")==0&&Raw(explorer,"Start_IrisRecommendations")==0,"privacy and recommendations preference round-trip");
            ProfileEngine.Undo(true);
            Check(!Raw(explorer,"Start_TrackProgs").HasValue&&!Raw(explorer,"Start_IrisRecommendations").HasValue,"privacy preferences restored");
            ShortcutRoundTrip(fake);
            string forged=Path.Combine(root,"000000000000000007.json");
            File.WriteAllText(forged,"{\"CreatedUtc\":\"fixture\",\"Version\":2,\"State\":\"pending\",\"Changes\":[{\"Id\":\"power-balanced\",\"Before\":null,\"BeforeScheme\":\"not-a-guid\",\"Restored\":false}]}");
            Reject<InvalidDataException>(()=>ProfileEngine.Undo(true),"invalid original scheme in journal cannot trigger Windows operation");
        } finally {
            ProfileEngine.TestPrefix=previousPrefix;ProfileEngine.Data=previousData;ProfileEngine.PlatformOverride=previousPlatform;
            Registry.CurrentUser.DeleteSubKeyTree(branch,false);
            Directory.Delete(root,true);
        }
        NativeRoundTrip();
    }

    private static void ShortcutRoundTrip(FakePlatform fake)
    {
        const string key="sticky-keys-shortcut-off";
        var keys=new[]{key};
        int original=fake.Sticky,writes=fake.Writes.Count;
        Check(new[]{"Gaming","Work","Developer","Balanced"}.All(p=>!ProfileEngine.Preset(p).Contains(key)),"shortcut is opt-in");
        Reject<InvalidOperationException>(()=>ProfileEngine.Apply(keys,true),"shortcut requires preview");
        Check(ProfileEngine.Preview(keys,true).Contains("Shortcut on → Shortcut off")&&fake.Writes.Count==writes,"shortcut preview is read only");
        fake.Sticky^=1;
        Reject<InvalidOperationException>(()=>ProfileEngine.Apply(keys,true),"changed accessibility state blocks stale preview");
        fake.Sticky=original;
        ProfileEngine.Preview(keys,true);ProfileEngine.Apply(keys,true);
        Check(fake.Sticky==(original&~4)&&fake.Writes.Count==writes+1,"only the five-Shift shortcut changed");
        ProfileEngine.Preview(keys,true);ProfileEngine.Apply(keys,true);
        Check(fake.Writes.Count==writes+1,"disabled shortcut is a no-op");
        fake.Sticky^=0x40;
        Reject<IOException>(()=>ProfileEngine.Undo(true),"undo refuses external accessibility changes");
        fake.Sticky^=0x40;
        ProfileEngine.UndoOne(key,true);
        Check(fake.Sticky==original,"exact Sticky Keys state restored");
        fake.IgnoreShortcutWrite=true;
        ProfileEngine.Preview(keys,true);
        Reject<IOException>(()=>ProfileEngine.Apply(keys,true),"shortcut readback mismatch blocks success");
        fake.IgnoreShortcutWrite=false;
        ProfileEngine.Undo(true);
        Check(fake.Sticky==original&&ProfileEngine.UndoableKeys().Length==0,"pending shortcut journal recovered");
    }

    private static void NativeRoundTrip()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")return;
        var native=new WindowsProfilePlatform();
        NativeVisualRoundTrip(native);
        NativePowerRoundTrip(native);
    }

    private static bool NativeUnavailable(Win32Exception error)
    {
        // Access, capability, or managed/remote session restrictions. Unexpected
        // native errors (including invalid parameters) still fail the test.
        return new[]{5,50,1260,1314,1459,1640}.Contains(error.NativeErrorCode);
    }

    private static void NativeVisualRoundTrip(WindowsProfilePlatform native)
    {
        bool? originalVisual=null;
        try{originalVisual=native.ReadVisual(VisualSetting.FullWindowDrag);}
        catch(Win32Exception error){Console.WriteLine("SKIP hosted Windows native visual setting unavailable: "+error.NativeErrorCode);}
        if(originalVisual.HasValue){
            bool original=originalVisual.Value;
            try{
                try{native.WriteVisual(VisualSetting.FullWindowDrag,!original);}
                catch(Win32Exception error){
                    if(!NativeUnavailable(error)||native.ReadVisual(VisualSetting.FullWindowDrag)!=original)throw;
                    Console.WriteLine("SKIP hosted Windows native visual change unavailable: "+error.NativeErrorCode);
                    return;
                }
                Check(native.ReadVisual(VisualSetting.FullWindowDrag)==!original,"hosted Windows native visual write and readback");
            } finally {
                if(native.ReadVisual(VisualSetting.FullWindowDrag)!=original)native.WriteVisual(VisualSetting.FullWindowDrag,original);
                Check(native.ReadVisual(VisualSetting.FullWindowDrag)==original,"hosted Windows native visual original restored");
            }
        }
    }

    private static void NativePowerRoundTrip(WindowsProfilePlatform native)
    {
        Guid originalPlan,alternate=Guid.Empty;
        try{
            originalPlan=native.ActivePowerPlan();native.RequirePowerPlan(originalPlan);
            foreach(Guid id in WindowsProfilePlatform.EnumeratePowerPlans().Where(x=>x!=originalPlan)){
                try{native.RequirePowerPlan(id);alternate=id;break;}catch(Win32Exception){}catch(InvalidOperationException){}
            }
        }catch(Win32Exception error){Console.WriteLine("SKIP hosted Windows native power setting unavailable: "+error.NativeErrorCode);return;}
        catch(InvalidOperationException error){Console.WriteLine("SKIP hosted Windows native power setting unavailable: "+error.Message);return;}
        if(alternate==Guid.Empty){Console.WriteLine("SKIP hosted Windows has no alternative allowed power plan.");return;}
        try{
            try{native.SetPowerPlan(alternate);}
            catch(Win32Exception error){
                if(!NativeUnavailable(error)||native.ActivePowerPlan()!=originalPlan)throw;
                Console.WriteLine("SKIP hosted Windows native power change unavailable: "+error.NativeErrorCode);return;
            }
            Check(native.ActivePowerPlan()==alternate,"hosted Windows native plan application");
        }finally{
            if(native.ActivePowerPlan()!=originalPlan)native.SetPowerPlan(originalPlan);
            Check(native.ActivePowerPlan()==originalPlan,"hosted Windows native original power plan restored");
        }
    }
}
