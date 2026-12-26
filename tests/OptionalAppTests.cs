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
        const string prefix="ms-windows-store://pdp/?ProductId=";
        Check(SystemEngine.OptionalAppStoreUri("Clipchamp.Clipchamp")==prefix+"9P1J8S7CCWWT","Clipchamp official listing");
        var unsupported=new[]{"Microsoft.WindowsMaps","Microsoft.XboxApp","Microsoft.XboxGameOverlay"};
        Check(unsupported.All(n=>SystemEngine.OptionalAppStoreUri(n)==null),"no unverified reinstallation offers");
        var links=names.Except(unsupported).Select(SystemEngine.OptionalAppStoreUri).ToArray();
        Check(links.Distinct().Count()==14&&links.All(uri=>uri!=null&&uri.StartsWith(prefix,StringComparison.Ordinal)&&uri.Length==prefix.Length+12),"distinct Store product links");
        foreach(bool english in new[]{false,true}){
            Check(names.All(n=>!String.IsNullOrWhiteSpace(SystemEngine.OptionalAppPurpose(n,english))&&
                SystemEngine.OptionalAppPurpose(n,english)!=SystemEngine.OptionalAppPurpose(n,!english)),"localized purpose for every supported app");
            Check(SystemEngine.OptionalAppRemovalResult("REMOVED\r\n",english).Contains(english?"verified":"подтверждено"),"verified removal");
            foreach(string result in new[]{"PRESENT","CHANGED","REMOVED extra","",null}){
                try{SystemEngine.OptionalAppRemovalResult(result,english);}
                catch(InvalidOperationException error){
                    Check(error.Message.Length>0,"unverified removal refused "+result);
                    continue;
                }
                throw new InvalidOperationException("Accepted removal outcome: "+result);
            }
        }
        foreach(string forbidden in new[]{"Microsoft.WindowsStore","Microsoft.SecHealthUI","Microsoft.WindowsDefender","Microsoft.MicrosoftEdge","Microsoft.DesktopAppInstaller","Microsoft.VCLibs.140.00","Microsoft.XboxIdentityProvider","'; Remove-AppxPackage"}){
            Reject(()=>SystemEngine.OptionalAppStoreUri(forbidden),"reject URI for "+forbidden);
            Reject(()=>SystemEngine.RemoveOptionalApp(new OptionalAppInfo{Name=forbidden,Family=forbidden+"_8wekyb3d8bbwe",Version="1.0.0.0",FullName="fixture",State="Removable"},true),"reject removal for "+forbidden);
        }
        Reject(()=>SystemEngine.RemoveOptionalApp(null,true),"missing reviewed identity");
        Reject(()=>SystemEngine.RemoveOptionalApp(new OptionalAppInfo{Name="Microsoft.Windows.Photos",State="Blocked"},true),"blocked selection");
        Reject(()=>SystemEngine.RemoveOptionalApp(new OptionalAppInfo{Name="Microsoft.Windows.Photos",Family="malicious",Version="1.0.0.0",FullName="fixture",State="Removable"},true),"unexpected publisher family");
    }
}
