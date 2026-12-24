using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Wsm
{
    public sealed class StartupEntry
    {
        public string Name, Command, Kind, State;
        public Guid? BackupId;
        internal bool Supported;
    }

    // Only HKCU Run is mutable. The journal lives outside Windows' startup keys,
    // and contains the exact unexpanded value and registry type for restoration.
    public static class StartupManager
    {
        private const string RunPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string JournalPath=@"Software\WindowsSetupManager\StartupTransactions";
        internal static string TestPrefix="";
        private sealed class Backup {public int Version;public string Name,Command,Kind;}
        private static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=256*1024,RecursionLimit=4};}
        private static string PathFor(string path){return TestPrefix+path;}
        private static bool Same(string left,string right){return String.Equals(left,right,StringComparison.OrdinalIgnoreCase);}
        private static bool Supported(string name,string command,string kind){
            return !String.IsNullOrEmpty(name)&&name.Length<=512&&name.IndexOf('\0')<0&&command!=null&&command.Length<=32767&&command.IndexOf('\0')<0&&
                (kind=="String"||kind=="ExpandString");
        }
        private static StartupEntry Read(RegistryKey key,string name){
            if(key==null||!key.GetValueNames().Contains(name,StringComparer.OrdinalIgnoreCase))return null;
            string kind=key.GetValueKind(name).ToString();
            string command=key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            bool supported=Supported(name,command,kind);
            return new StartupEntry{Name=name,Kind=kind,Command=command,Supported=supported,State=supported?"Registered":"Unsupported"};
        }
        private static bool Matches(StartupEntry entry,string name,string kind,string command){
            return entry!=null&&entry.Supported&&Same(entry.Name,name)&&entry.Kind==kind&&entry.Command==command;
        }
        private static bool SameBackup(Backup first,Backup second){
            return first!=null&&second!=null&&first.Version==second.Version&&first.Name==second.Name&&
                first.Command==second.Command&&first.Kind==second.Kind;
        }
        private static void RequireBackup(RegistryKey key,Guid id,Backup expected){
            Backup actual;
            if(!ReadBackups(key).TryGetValue(id,out actual)||!SameBackup(expected,actual))
                throw new InvalidOperationException("Startup journal changed. Refresh the list.");
        }
        private static bool MatchesBackupFields(JavaScriptSerializer serializer,Backup backup,string value){
            // Reflection order varies between framework builds. Consume each exact
            // writer-produced member once, including JSON escaping and scalar type.
            var members=new List<string>{
                "\"Version\":1",
                "\"Name\":"+serializer.Serialize(backup.Name),
                "\"Command\":"+serializer.Serialize(backup.Command),
                "\"Kind\":"+serializer.Serialize(backup.Kind)
            };
            if(value[0]!='{')return false;
            int position=1;
            while(members.Count>0){
                int index=members.FindIndex(member=>position+member.Length<value.Length &&
                    String.CompareOrdinal(value,position,member,0,member.Length)==0);
                if(index<0)return false;
                position+=members[index].Length;
                members.RemoveAt(index);
                if(value[position++]!=(members.Count==0?'}':','))return false;
            }
            return position==value.Length;
        }
        private static Dictionary<Guid,Backup> ReadBackups(RegistryKey key){
            var result=new Dictionary<Guid,Backup>();
            if(key==null)return result;
            if(key.ValueCount>1024)throw new InvalidDataException("Startup journal limit exceeded.");
            foreach(string name in key.GetValueNames()){
                Guid id;if(!Guid.TryParseExact(name,"N",out id)||id==Guid.Empty||key.GetValueKind(name)!=RegistryValueKind.String)throw new InvalidDataException("Invalid startup journal entry.");
                string value=key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if(String.IsNullOrEmpty(value)||value.Length>256*1024)throw new InvalidDataException("Invalid startup backup size.");
                var serializer=Json();Backup backup;
                try{backup=serializer.Deserialize<Backup>(value);}
                catch(ArgumentException error){throw new InvalidDataException("Invalid startup backup format.",error);}
                catch(InvalidOperationException error){throw new InvalidDataException("Invalid startup backup format.",error);}
                // Records are generated by this writer. Reject duplicate or
                // unexpected properties and coercions accepted by the serializer.
                if(backup==null||backup.Version!=1||!Supported(backup.Name,backup.Command,backup.Kind)||
                    !MatchesBackupFields(serializer,backup,value)||result.Values.Any(b=>Same(b.Name,backup.Name)))
                    throw new InvalidDataException("Invalid startup backup.");
                result.Add(id,backup);
            }
            return result;
        }
        private static T Locked<T>(Func<T> action){
            string sid=WindowsIdentity.GetCurrent().User.Value;
            using(var mutex=new Mutex(false,@"Global\WSM.Startup."+sid)){
                bool acquired=false;
                try{try{acquired=mutex.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
                    if(!acquired)throw new InvalidOperationException("Another startup operation is running.");return action();}
                finally{if(acquired)mutex.ReleaseMutex();}
            }
        }
        public static StartupEntry[] List(){return Locked(()=>{
            using(var run=Registry.CurrentUser.OpenSubKey(PathFor(RunPath)))
            using(var journal=Registry.CurrentUser.OpenSubKey(PathFor(JournalPath))){
                var entries=new List<StartupEntry>();var backups=ReadBackups(journal);
                if(run!=null)foreach(string name in run.GetValueNames())if(!backups.Values.Any(b=>Same(b.Name,name))){var item=Read(run,name);if(item!=null)entries.Add(item);}
                foreach(var item in backups){
                    var b=item.Value;var current=Read(run,b.Name);
                    entries.Add(new StartupEntry{Name=b.Name,Command=b.Command,Kind=b.Kind,BackupId=item.Key,Supported=true,
                        State=current==null?"Disabled":Matches(current,b.Name,b.Kind,b.Command)?"AlreadyRegistered":"Conflict"});
                }
                return entries.OrderBy(e=>e.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
        });}
        public static string Disable(StartupEntry approved,bool en){return Locked(()=>{
            if(approved==null||approved.BackupId.HasValue||!Supported(approved.Name,approved.Command,approved.Kind))throw new ArgumentException("Unsupported startup selection.");
            using(var run=Registry.CurrentUser.OpenSubKey(PathFor(RunPath),true)){
                if(!Matches(Read(run,approved.Name),approved.Name,approved.Kind,approved.Command))throw new InvalidOperationException("Startup entry changed. Refresh the list.");
                using(var journal=Registry.CurrentUser.CreateSubKey(PathFor(JournalPath))){
                    var backups=ReadBackups(journal);
                    if(backups.Count>=1024||backups.Values.Any(b=>Same(b.Name,approved.Name)))throw new InvalidOperationException("A startup backup already exists or the journal is full.");
                    Guid id=Guid.NewGuid();
                    var backup=new Backup{Version=1,Name=approved.Name,Kind=approved.Kind,Command=approved.Command};
                    journal.SetValue(id.ToString("N"),Json().Serialize(backup),RegistryValueKind.String);journal.Flush();
                    RequireBackup(journal,id,backup);
                    if(!Matches(Read(run,approved.Name),approved.Name,approved.Kind,approved.Command))throw new InvalidOperationException("Startup entry changed during backup. Refresh the list.");
                    run.DeleteValue(approved.Name,true);run.Flush();
                    if(Read(run,approved.Name)!=null)throw new IOException("Startup entry reappeared. Refresh the list.");
                    return en?"Startup registration removed. Original preserved for restoration.":"Запись автозагрузки отключена. Исходная запись сохранена для восстановления.";
                }
            }
        });}
        public static string Restore(StartupEntry approved,bool en){return Locked(()=>{
            if(approved==null||!approved.BackupId.HasValue)throw new ArgumentException("Invalid startup backup selection.");
            using(var journal=Registry.CurrentUser.OpenSubKey(PathFor(JournalPath),true)){
                Backup backup;
                if(!ReadBackups(journal).TryGetValue(approved.BackupId.Value,out backup)||!Same(backup.Name,approved.Name)||backup.Kind!=approved.Kind||backup.Command!=approved.Command)
                    throw new InvalidOperationException("Startup backup changed. Refresh the list.");
                using(var run=Registry.CurrentUser.OpenSubKey(PathFor(RunPath),true)){
                    var current=Read(run,backup.Name);
                    if(current!=null&&!Matches(current,backup.Name,backup.Kind,backup.Command))throw new InvalidOperationException("Another startup registration exists with this name. Restoration stopped.");
                }
                using(var run=Registry.CurrentUser.CreateSubKey(PathFor(RunPath))){
                    var current=Read(run,backup.Name);
                    RequireBackup(journal,approved.BackupId.Value,backup);
                    if(current==null){run.SetValue(backup.Name,backup.Command,(RegistryValueKind)Enum.Parse(typeof(RegistryValueKind),backup.Kind));run.Flush();}
                    else if(!Matches(current,backup.Name,backup.Kind,backup.Command))throw new InvalidOperationException("Startup registration changed during restoration.");
                    if(!Matches(Read(run,backup.Name),backup.Name,backup.Kind,backup.Command))throw new IOException("Startup restoration readback failed.");
                    RequireBackup(journal,approved.BackupId.Value,backup);
                    journal.DeleteValue(approved.BackupId.Value.ToString("N"),true);journal.Flush();
                    return en?"Original startup registration restored.":"Исходная запись автозагрузки восстановлена.";
                }
            }
        });}
    }
}
