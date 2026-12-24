using System;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using Wsm;

internal static class StartupManagerTests
{
    private static void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);Console.WriteLine("PASS startup manager: "+name);}
    private static void Reject(Action action,string name){try{action();}catch(InvalidOperationException){Check(true,name);return;}throw new InvalidOperationException("Accepted: "+name);}
    private static void RejectMalformed(Action action,string name){try{action();}catch(InvalidDataException){Check(true,name);return;}throw new InvalidOperationException("Accepted: "+name);}
    internal static void Run(){
        string old=StartupManager.TestPrefix,branch=@"Software\WSM-Startup-Tests\"+Guid.NewGuid().ToString("N");
        StartupManager.TestPrefix=branch+"\\";string run=StartupManager.TestPrefix+@"Software\Microsoft\Windows\CurrentVersion\Run";
        const string original="%SystemRoot%\\example.exe /arg";
        try{
            Check(StartupManager.List().Length==0,"empty list");
            using(var key=Registry.CurrentUser.CreateSubKey(run)){
                key.SetValue("Fixture",original,RegistryValueKind.ExpandString);key.SetValue("Sibling","example.exe",RegistryValueKind.String);key.SetValue("Unknown",42,RegistryValueKind.DWord);
            }
            var first=StartupManager.List().Single(e=>e.Name=="Fixture");
            Check(first.Command==original&&first.Kind=="ExpandString","unexpanded string and type retained");
            Check(StartupManager.List().Single(e=>e.Name=="Unknown").State=="Unsupported","unsupported value is read-only");
            using(var key=Registry.CurrentUser.OpenSubKey(run,true))key.SetValue("Fixture","changed.exe",RegistryValueKind.String);
            Reject(()=>StartupManager.Disable(first,true),"stale preview refused");
            using(var key=Registry.CurrentUser.OpenSubKey(run,true))key.SetValue("Fixture",original,RegistryValueKind.ExpandString);
            StartupManager.Disable(first,true);
            var disabled=StartupManager.List().Single(e=>e.Name=="Fixture");
            Check(disabled.State=="Disabled"&&disabled.BackupId.HasValue&&disabled.Command==original,"durable backup after disable");
            using(var key=Registry.CurrentUser.OpenSubKey(run))Check(key.GetValue("Fixture")==null&&(string)key.GetValue("Sibling")=="example.exe","only selected entry removed");
            string journal=StartupManager.TestPrefix+@"Software\WindowsSetupManager\StartupTransactions",id=disabled.BackupId.Value.ToString("N");
            using(var key=Registry.CurrentUser.OpenSubKey(journal,true)){
                string exact=(string)key.GetValue(id,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                string reordered="{\"Kind\":\"ExpandString\",\"Command\":\"%SystemRoot%\\\\example.exe /arg\",\"Version\":1,\"Name\":\"Fixture\"}";
                key.SetValue(id,reordered,RegistryValueKind.String);
                Check(StartupManager.List().Single(e=>e.Name=="Fixture").Command==original,"backup member order is independent of reflection order");
                foreach(string malformed in new[]{exact.Substring(0,exact.Length-1)+",\"Command\":\"duplicate.exe\"}",
                    reordered.Replace("\"Version\":1","\"Version\":1,\"Version\":1"),
                    exact.Substring(0,exact.Length-1)+",\"Unexpected\":true}",exact.Replace("\"Version\":1","\"Version\":\"1\"")}){
                    key.SetValue(id,malformed,RegistryValueKind.String);key.Flush();
                    RejectMalformed(()=>StartupManager.List(),"ambiguous or noncanonical startup backup refused");
                    RejectMalformed(()=>StartupManager.Restore(disabled,true),"malformed backup cannot re-register a command");
                    using(var current=Registry.CurrentUser.OpenSubKey(run))Check(current.GetValue("Fixture")==null&&
                        (string)key.GetValue(id,null,RegistryValueOptions.DoNotExpandEnvironmentNames)==malformed,"malformed journal and absent source remain untouched");
                }
                key.SetValue(id,exact,RegistryValueKind.String);key.Flush();
            }
            using(var key=Registry.CurrentUser.OpenSubKey(run,true))key.SetValue("Fixture","replacement.exe",RegistryValueKind.String);
            Check(StartupManager.List().Single(e=>e.Name=="Fixture").State=="Conflict","external conflict surfaced");
            Reject(()=>StartupManager.Restore(disabled,true),"restore refuses overwrite");
            using(var key=Registry.CurrentUser.OpenSubKey(run,true)){Check((string)key.GetValue("Fixture")=="replacement.exe","external edit remains");key.DeleteValue("Fixture");}
            StartupManager.Restore(disabled,true);
            using(var key=Registry.CurrentUser.OpenSubKey(run))Check(key.GetValueKind("Fixture")==RegistryValueKind.ExpandString&&(string)key.GetValue("Fixture",null,RegistryValueOptions.DoNotExpandEnvironmentNames)==original,"exact restoration");
            var restored=StartupManager.List().Single(e=>e.Name=="Fixture");Check(!restored.BackupId.HasValue,"journal finalized");
            StartupManager.Disable(restored,true);disabled=StartupManager.List().Single(e=>e.Name=="Fixture");
            using(var key=Registry.CurrentUser.OpenSubKey(run,true))key.SetValue("Fixture",original,RegistryValueKind.ExpandString);
            Check(StartupManager.List().Single(e=>e.Name=="Fixture").State=="AlreadyRegistered","interrupted restoration detected");
            StartupManager.Restore(disabled,true);
            Check(StartupManager.List().Single(e=>e.Name=="Fixture").State=="Registered","interruption reconciled without duplicate registration");
        }finally{StartupManager.TestPrefix=old;Registry.CurrentUser.DeleteSubKeyTree(branch,false);}
    }
}
