using System;
using System.Linq;
using Wsm;

internal static class OptionalAppTests
{
    private static void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);Console.WriteLine("PASS optional apps: "+name);}
    private static void Reject(Action action,string name){try{action();}catch(ArgumentException){Check(true,name);return;}throw new InvalidOperationException("Accepted: "+name);}
    internal static void Run(){
        var actions=SystemEngine.MaintenanceActions("apps",true);
        Check(actions.Length==17&&actions.Select(a=>a.Id).Distinct().Count()==17,"fixed catalog");
        var names=actions.Select(a=>a.Id.Substring("maint.remove.".Length)).ToArray();
        Check(new[]{"Microsoft.GamingApp","Microsoft.YourPhone","Clipchamp.Clipchamp","Microsoft.Todos","Microsoft.Windows.Photos","Microsoft.WindowsCamera","Microsoft.WindowsSoundRecorder","Microsoft.ZuneMusic","MicrosoftCorporationII.QuickAssist"}.All(names.Contains),"requested optional apps included");
        foreach(string name in names)Check(SystemEngine.OptionalAppStoreUri(name).StartsWith("ms-windows-store://search/?query=",StringComparison.Ordinal),name+" Store search URI");
        foreach(string forbidden in new[]{"Microsoft.WindowsStore","Microsoft.SecHealthUI","Microsoft.WindowsDefender","Microsoft.MicrosoftEdge","Microsoft.DesktopAppInstaller","Microsoft.VCLibs.140.00","Microsoft.XboxIdentityProvider","'; Remove-AppxPackage"}){
            Reject(()=>SystemEngine.OptionalAppStoreUri(forbidden),"reject URI for "+forbidden);
            Reject(()=>SystemEngine.RemoveOptionalApp(new OptionalAppInfo{Name=forbidden,Family=forbidden+"_8wekyb3d8bbwe",Version="1.0.0.0",FullName="fixture",State="Removable"},true),"reject removal for "+forbidden);
        }
        Reject(()=>SystemEngine.RemoveOptionalApp(null,true),"missing reviewed identity");
        Reject(()=>SystemEngine.RemoveOptionalApp(new OptionalAppInfo{Name="Microsoft.Windows.Photos",State="Blocked"},true),"blocked selection");
        Reject(()=>SystemEngine.RemoveOptionalApp(new OptionalAppInfo{Name="Microsoft.Windows.Photos",Family="malicious",Version="1.0.0.0",FullName="fixture",State="Removable"},true),"unexpected publisher family");
    }
}
