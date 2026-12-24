using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Xml;

namespace Wsm
{
    public enum ScheduledStartupStatus { Complete, Partial, Unavailable, Cancelled }
    public enum ScheduledStartupClassification { BootOrLogon, Other, Unclassified }
    public enum ScheduledTaskPrincipal { CurrentUser, System, Group, OtherSid, Unknown }
    public sealed class ScheduledStartupTrigger
    {
        public string Kind {get;internal set;}
        public bool? Enabled {get;internal set;}
        public ScheduledTaskPrincipal? LogonUser {get;internal set;}
    }
    public sealed class ScheduledStartupAction
    {
        public string Kind {get;internal set;}
        public string ExecPath {get;internal set;}
    }
    public sealed class ScheduledStartupEntry
    {
        public string Path {get;internal set;}
        public string Name {get;internal set;}
        public ScheduledStartupClassification Classification {get;internal set;}
        public bool? Enabled {get;internal set;}
        public int? State {get;internal set;}
        public DateTime? LastRunLocal {get;internal set;}
        public DateTime? NextRunLocal {get;internal set;}
        public uint? LastResult {get;internal set;}
        public ScheduledTaskPrincipal Principal {get;internal set;}
        public string RunLevel {get;internal set;}
        public ScheduledStartupTrigger[] Triggers {get;internal set;}
        public ScheduledStartupAction[] Actions {get;internal set;}
        public bool Incomplete {get;internal set;}
    }
    public sealed class ScheduledStartupInventory
    {
        public ScheduledStartupStatus Status {get;internal set;}
        public DateTime ObservedUtc {get;internal set;}
        public int FoldersReviewed {get;internal set;}
        public int TasksReviewed {get;internal set;}
        public int OtherTasks {get;internal set;}
        public int UnclassifiedTasks {get;internal set;}
        public int IncompleteTasks {get;internal set;}
        public int InaccessibleFolders {get;internal set;}
        public bool LimitReached {get;internal set;}
        public ScheduledStartupEntry[] Entries {get;internal set;}
    }
    internal sealed class TaskRaw
    {
        internal string Path,Name,Xml;
        internal bool? Enabled;
        internal int? State;
        internal DateTime? LastRun,NextRun;
        internal uint? LastResult;
        internal bool Incomplete;
    }
    internal sealed class TaskFolderRead
    {
        internal readonly List<string> Children=new List<string>();
        internal readonly List<TaskRaw> Tasks=new List<TaskRaw>();
        internal bool Incomplete,LimitReached;
    }
    internal interface IScheduledStartupReader : IDisposable
    {
        TaskFolderRead ReadFolder(string path,int tasksLeft,int foldersLeft,int xmlLeft,CancellationToken cancellation,Func<bool> expired);
    }
    public static class ScheduledStartupTasks
    {
        internal const int MaxFolders=512,MaxTasks=2048,MaxXml=65536,MaxTotalXml=8*1024*1024,MaxDepth=32,MaxItems=128;
        private const string Ns="http://schemas.microsoft.com/windows/2004/02/mit/task";
        private static readonly string[] KnownTriggers={"BootTrigger","LogonTrigger","CalendarTrigger","TimeTrigger","EventTrigger",
            "IdleTrigger","RegistrationTrigger","SessionStateChangeTrigger","WnfStateChangeTrigger"};
        private static readonly string[] KnownActions={"Exec","ComHandler","SendEmail","ShowMessage"};
        public static ScheduledStartupInventory Read(CancellationToken cancellation)
        {
            using(var identity=WindowsIdentity.GetCurrent()){
                return ReadCore(()=>new ComScheduledStartupReader(),identity.User==null?null:identity.User.Value,identity.Name,
                    cancellation,MaxFolders,MaxTasks,MaxTotalXml,TimeSpan.FromSeconds(15));
            }
        }
        internal static ScheduledStartupInventory ReadCore(Func<IScheduledStartupReader> factory,string sid,string account,
            CancellationToken cancellation,int folderLimit,int taskLimit,int xmlLimit,TimeSpan budget)
        {
            var result=new ScheduledStartupInventory{Status=ScheduledStartupStatus.Unavailable};
            var entries=new List<ScheduledStartupEntry>();
            var folders=new Queue<string>();folders.Enqueue("\\");
            var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenTasks=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var clock=Stopwatch.StartNew();
            Func<bool> expired=()=>clock.Elapsed>=budget;
            int xmlRemaining=xmlLimit;
            try{
                cancellation.ThrowIfCancellationRequested();
                using(var reader=factory()){
                    while(folders.Count>0){
                        cancellation.ThrowIfCancellationRequested();
                        if(result.FoldersReviewed>=folderLimit||result.TasksReviewed>=taskLimit||xmlRemaining<=0||expired()){
                            result.LimitReached=true;break;
                        }
                        string path=folders.Dequeue();
                        if(!visited.Add(path)){result.InaccessibleFolders++;continue;}
                        result.FoldersReviewed++;
                        TaskFolderRead folder;
                        try{
                            folder=reader.ReadFolder(path,taskLimit-result.TasksReviewed,folderLimit-visited.Count-folders.Count,
                                xmlRemaining,cancellation,expired);
                        }catch(OperationCanceledException){throw;}
                        catch(Exception){result.InaccessibleFolders++;continue;}
                        if(folder==null){result.InaccessibleFolders++;continue;}
                        if(folder.Incomplete)result.InaccessibleFolders++;
                        if(folder.LimitReached)result.LimitReached=true;
                        foreach(var raw in folder.Tasks){
                            cancellation.ThrowIfCancellationRequested();
                            if(result.TasksReviewed>=taskLimit||expired()){result.LimitReached=true;break;}
                            result.TasksReviewed++;
                            if(raw!=null&&raw.Xml!=null){
                                if(raw.Xml.Length>xmlRemaining){raw.Xml=null;raw.Incomplete=true;result.LimitReached=true;}
                                else xmlRemaining-=raw.Xml.Length;
                            }
                            var entry=Parse(raw,sid,account);
                            if(entry.Path!=null&&(!IsDirectChild(path,entry.Path)||!String.Equals(entry.Path.Substring(entry.Path.LastIndexOf('\\')+1),entry.Name,StringComparison.OrdinalIgnoreCase))){
                                entry.Classification=ScheduledStartupClassification.Unclassified;entry.Incomplete=true;
                            }
                            if(entry.Path!=null&&!seenTasks.Add(entry.Path)){
                                entry.Classification=ScheduledStartupClassification.Unclassified;entry.Incomplete=true;
                            }
                            if(entry.Incomplete)result.IncompleteTasks++;
                            if(entry.Classification==ScheduledStartupClassification.Other)result.OtherTasks++;
                            else {
                                if(entry.Classification==ScheduledStartupClassification.Unclassified)result.UnclassifiedTasks++;
                                entries.Add(entry);
                            }
                        }
                        foreach(var child in folder.Children){
                            if(expired()||visited.Count+folders.Count>=folderLimit){result.LimitReached=true;break;}
                            if(!ValidPath(child)||child=="\\"||!IsDirectChild(path,child)){
                                result.InaccessibleFolders++;continue;
                            }
                            folders.Enqueue(child);
                        }
                    }
                }
                cancellation.ThrowIfCancellationRequested();
                result.Status=result.LimitReached||result.IncompleteTasks!=0||result.UnclassifiedTasks!=0||result.InaccessibleFolders!=0?
                    ScheduledStartupStatus.Partial:ScheduledStartupStatus.Complete;
                if(result.FoldersReviewed==1&&result.InaccessibleFolders==1&&result.TasksReviewed==0)result.Status=ScheduledStartupStatus.Unavailable;
            }catch(OperationCanceledException){result.Status=ScheduledStartupStatus.Cancelled;}
            catch(Exception){result.Status=entries.Count==0?ScheduledStartupStatus.Unavailable:ScheduledStartupStatus.Partial;}
            finally{result.ObservedUtc=DateTime.UtcNow;result.Entries=entries.ToArray();}
            return result;
        }
        internal static bool ValidPath(string value)
        {
            return !String.IsNullOrEmpty(value)&&value.Length<=1024&&value[0]=='\\'&&!value.Any(Char.IsControl)&&
                (value=="\\"||!value.EndsWith("\\",StringComparison.Ordinal)&&
                value.Substring(1).Split('\\').All(part=>part.Length>0&&part!="."&&part!=".."));
        }
        private static bool IsDirectChild(string parent,string child)
        {
            int index=child.LastIndexOf('\\');
            string actual=index==0?"\\":child.Substring(0,index);
            return String.Equals(parent,actual,StringComparison.OrdinalIgnoreCase);
        }
        internal static string Bound(string value,int max)
        {
            return value!=null&&value.Length<=max&&!value.Any(Char.IsControl)?value:null;
        }
        private static XmlReaderSettings Settings()
        {
            return new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaxXml,
                MaxCharactersFromEntities=0,IgnoreComments=true};
        }
        private static XmlElement Single(XmlElement parent,string name)
        {
            if(parent==null)return null;
            var matches=parent.ChildNodes.OfType<XmlElement>().Where(e=>e.NamespaceURI==Ns&&e.LocalName==name).ToArray();
            if(matches.Length>1)throw new InvalidDataException("Duplicate task XML field.");
            return matches.Length==0?null:matches[0];
        }
        private static string Value(XmlElement parent,string name,int limit)
        {
            var element=Single(parent,name);
            if(element==null)return null;
            if(element.ChildNodes.OfType<XmlElement>().Any())throw new InvalidDataException("Unexpected task XML content.");
            return Bound(element.InnerText,limit);
        }
        private static bool? TriggerEnabled(XmlElement trigger)
        {
            if(Single(trigger,"Enabled")==null)return true;
            string value=Value(trigger,"Enabled",10);
            if(value=="true"||value=="1")return true;
            if(value=="false"||value=="0")return false;
            return null;
        }
        private static ScheduledTaskPrincipal Classify(string value,string sid,string account)
        {
            if(String.IsNullOrEmpty(value))return ScheduledTaskPrincipal.Unknown;
            if(String.Equals(value,account,StringComparison.OrdinalIgnoreCase)||String.Equals(value,sid,StringComparison.OrdinalIgnoreCase))
                return ScheduledTaskPrincipal.CurrentUser;
            if(String.Equals(value,"SYSTEM",StringComparison.OrdinalIgnoreCase)||String.Equals(value,@"NT AUTHORITY\SYSTEM",StringComparison.OrdinalIgnoreCase)||
                String.Equals(value,@"NT AUTHORITY\LOCAL SERVICE",StringComparison.OrdinalIgnoreCase)||String.Equals(value,@"NT AUTHORITY\NETWORK SERVICE",StringComparison.OrdinalIgnoreCase))
                return ScheduledTaskPrincipal.System;
            try{
                var identity=new SecurityIdentifier(value);
                if(identity.IsWellKnown(WellKnownSidType.LocalSystemSid)||identity.IsWellKnown(WellKnownSidType.LocalServiceSid)||
                    identity.IsWellKnown(WellKnownSidType.NetworkServiceSid))return ScheduledTaskPrincipal.System;
                return ScheduledTaskPrincipal.OtherSid;
            }catch(ArgumentException){return ScheduledTaskPrincipal.Unknown;}
        }
        private static string ExecPath(string value)
        {
            if(String.IsNullOrEmpty(value)||value.IndexOfAny(new[]{'"','|','<','>','*','?',';'})>=0)return null;
            // The XML Command field is distinct from Arguments. Preserve a
            // syntactically recognizable executable path without expanding it.
            string extension;
            try{extension=Path.GetExtension(value);}
            catch(ArgumentException){return null;}
            if(!new[]{".exe",".com",".cmd",".bat",".ps1"}.Contains(extension,StringComparer.OrdinalIgnoreCase))return null;
            if(value.IndexOf(':')>=0&&(value.Length<3||value[1]!=':'||!Char.IsLetter(value[0])||value[2]!='\\'||value.IndexOf(':',2)>=0))return null;
            if(value.IndexOf('\\')<0&&value.Any(Char.IsWhiteSpace))return null;
            return value;
        }
        internal static ScheduledStartupEntry Parse(TaskRaw raw,string sid,string account)
        {
            var entry=new ScheduledStartupEntry{Classification=ScheduledStartupClassification.Unclassified,
                Triggers=new ScheduledStartupTrigger[0],Actions=new ScheduledStartupAction[0],Principal=ScheduledTaskPrincipal.Unknown};
            if(raw==null){entry.Incomplete=true;return entry;}
            entry.Path=ValidPath(raw.Path)&&raw.Path!="\\"?raw.Path:null;entry.Name=Bound(raw.Name,512);
            entry.Enabled=raw.Enabled;entry.State=raw.State;entry.LastRunLocal=raw.LastRun;entry.NextRunLocal=raw.NextRun;entry.LastResult=raw.LastResult;
            entry.Incomplete=raw.Incomplete||entry.Path==null||entry.Name==null||!entry.Enabled.HasValue||!entry.State.HasValue;
            try{
                if(String.IsNullOrEmpty(raw.Xml)||raw.Xml.Length>MaxXml)throw new InvalidDataException("Task XML unavailable.");
                using(var input=new StringReader(raw.Xml))
                using(var reader=XmlReader.Create(input,Settings())){
                    while(reader.Read())if(reader.Depth>MaxDepth)throw new InvalidDataException("Task XML depth limit exceeded.");
                }
                var doc=new XmlDocument{XmlResolver=null};
                using(var input=new StringReader(raw.Xml))
                using(var reader=XmlReader.Create(input,Settings()))doc.Load(reader);
                var root=doc.DocumentElement;
                if(root==null||root.NamespaceURI!=Ns||root.LocalName!="Task")throw new InvalidDataException("Unknown task XML root.");
                var triggers=Single(root,"Triggers");
                var triggerRows=triggers==null?new XmlElement[0]:triggers.ChildNodes.OfType<XmlElement>().ToArray();
                if(triggerRows.Length>MaxItems)throw new InvalidDataException("Trigger limit exceeded.");
                var selected=new List<ScheduledStartupTrigger>();
                bool hasStartup=false,unknownTrigger=false;
                foreach(var trigger in triggerRows){
                    string kind=trigger.NamespaceURI==Ns&&KnownTriggers.Contains(trigger.LocalName)?trigger.LocalName:"Unknown";
                    bool startup=kind=="BootTrigger"||kind=="LogonTrigger";
                    hasStartup|=startup;unknownTrigger|=kind=="Unknown";
                    bool? enabled=kind=="Unknown"?null:TriggerEnabled(trigger);
                    if(!enabled.HasValue)entry.Incomplete=true;
                    selected.Add(new ScheduledStartupTrigger{Kind=kind,Enabled=enabled,
                        LogonUser=kind=="LogonTrigger"?(ScheduledTaskPrincipal?)Classify(Value(trigger,"UserId",512),sid,account):null});
                }
                entry.Triggers=selected.ToArray();
                entry.Classification=hasStartup?ScheduledStartupClassification.BootOrLogon:
                    unknownTrigger?ScheduledStartupClassification.Unclassified:ScheduledStartupClassification.Other;
                var principals=Single(root,"Principals");
                var principalRows=principals==null?new XmlElement[0]:principals.ChildNodes.OfType<XmlElement>().ToArray();
                if(principalRows.Length==1&&principalRows[0].NamespaceURI==Ns&&principalRows[0].LocalName=="Principal"){
                    var principal=principalRows[0];
                    entry.Principal=Single(principal,"GroupId")!=null?ScheduledTaskPrincipal.Group:Classify(Value(principal,"UserId",512),sid,account);
                    string runLevel=Value(principal,"RunLevel",32);
                    if(runLevel=="HighestAvailable"||runLevel=="LeastPrivilege")entry.RunLevel=runLevel;
                    else if(Single(principal,"RunLevel")==null)entry.RunLevel="LeastPrivilege";
                    else entry.Incomplete=true;
                }else entry.Incomplete=true;
                var actions=Single(root,"Actions");
                var actionRows=actions==null?new XmlElement[0]:actions.ChildNodes.OfType<XmlElement>().ToArray();
                if(actionRows.Length>MaxItems)throw new InvalidDataException("Action limit exceeded.");
                entry.Actions=actionRows.Select(action=>{
                    string kind=action.NamespaceURI==Ns&&KnownActions.Contains(action.LocalName)?action.LocalName:"Unknown";
                    string command=kind=="Exec"?ExecPath(Value(action,"Command",4096)):null;
                    if(kind=="Unknown"||(kind=="Exec"&&String.IsNullOrEmpty(command)))entry.Incomplete=true;
                    return new ScheduledStartupAction{Kind=kind,ExecPath=command};
                }).ToArray();
                if(entry.Principal==ScheduledTaskPrincipal.Unknown||unknownTrigger)entry.Incomplete=true;
            }catch(Exception){entry.Classification=ScheduledStartupClassification.Unclassified;entry.Incomplete=true;}
            return entry;
        }
        private static string T(bool en,string ru,string english){return en?english:ru;}
        private static string NullableLabel(bool? value,bool en)
        {
            return value.HasValue?(value.Value?T(en,"Да","Yes"):T(en,"Нет","No")):T(en,"Недоступно","Unavailable");
        }
        private static string PrincipalLabel(ScheduledTaskPrincipal principal,bool en)
        {
            switch(principal){
                case ScheduledTaskPrincipal.CurrentUser:return T(en,"Текущий пользователь","Current user");
                case ScheduledTaskPrincipal.System:return T(en,"Системная учётная запись","System account");
                case ScheduledTaskPrincipal.Group:return T(en,"Группа","Group");
                case ScheduledTaskPrincipal.OtherSid:return T(en,"Другой SID","Other SID");
                default:return T(en,"Не определён","Unclassified");
            }
        }
        public static string EntryReport(ScheduledStartupEntry entry,bool en)
        {
            if(entry==null)throw new ArgumentNullException("entry");
            var text=new StringBuilder();
            text.AppendLine(entry.Path??entry.Name??T(en,"Имя недоступно","Name unavailable"));
            text.AppendLine(T(en,"Классификация: ","Classification: ")+entry.Classification);
            text.AppendLine(T(en,"Включена: ","Enabled: ")+NullableLabel(entry.Enabled,en));
            text.AppendLine(T(en,"Состояние (код Windows): ","State (Windows code): ")+
                (entry.State.HasValue?entry.State.Value.ToString(CultureInfo.InvariantCulture):T(en,"Недоступно","Unavailable")));
            text.AppendLine(T(en,"Учетная запись: ","Principal: ")+PrincipalLabel(entry.Principal,en));
            text.AppendLine(T(en,"Уровень запуска: ","Run level: ")+(entry.RunLevel??T(en,"Недоступно","Unavailable")));
            text.AppendLine(T(en,"Последний запуск (местное время): ","Last run (local time): ")+
                (entry.LastRunLocal.HasValue?entry.LastRunLocal.Value.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture):T(en,"Недоступно","Unavailable")));
            text.AppendLine(T(en,"Следующий запуск (местное время): ","Next run (local time): ")+
                (entry.NextRunLocal.HasValue?entry.NextRunLocal.Value.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture):T(en,"Недоступно","Unavailable")));
            text.AppendLine(T(en,"Последний результат: ","Last result: ")+(entry.LastResult.HasValue?
                "0x"+entry.LastResult.Value.ToString("X8",CultureInfo.InvariantCulture):T(en,"Недоступно","Unavailable")));
            text.AppendLine(T(en,"Триггеры: ","Triggers: ")+entry.Triggers.Length);
            foreach(var trigger in entry.Triggers)text.AppendLine(trigger.Kind+" · "+T(en,"включён: ","enabled: ")+NullableLabel(trigger.Enabled,en)+
                (trigger.LogonUser.HasValue?" · "+PrincipalLabel(trigger.LogonUser.Value,en):""));
            text.AppendLine(T(en,"Действия: ","Actions: ")+entry.Actions.Length);
            foreach(var action in entry.Actions)text.AppendLine(action.Kind+(action.Kind=="Exec"?" · "+(action.ExecPath??T(en,"Путь недоступен","Path unavailable")):""));
            if(entry.Incomplete)text.AppendLine(T(en,"Некоторые сведения недоступны.","Some details were unavailable."));
            return text.ToString();
        }
        public static string Report(ScheduledStartupInventory result,bool en)
        {
            if(result==null)throw new ArgumentNullException("result");
            var text=new StringBuilder();
            text.AppendLine(T(en,"Задачи запуска и входа","Boot and logon tasks")+" · "+result.ObservedUtc.ToString("u",CultureInfo.InvariantCulture));
            text.AppendLine(T(en,"Состояние: ","Status: ")+result.Status);
            text.AppendLine(T(en,"Папок проверено: ","Folders reviewed: ")+result.FoldersReviewed+" · "+T(en,"задач проверено: ","tasks reviewed: ")+result.TasksReviewed);
            text.AppendLine(T(en,"Другие задачи: ","Other tasks: ")+result.OtherTasks+" · "+T(en,"Не классифицировано: ","Unclassified: ")+result.UnclassifiedTasks);
            text.AppendLine(T(en,"Неполные задачи: ","Incomplete tasks: ")+result.IncompleteTasks+" · "+T(en,"Недоступные папки: ","Inaccessible folders: ")+result.InaccessibleFolders);
            if(result.LimitReached)text.AppendLine(T(en,"Достигнут предел чтения.","Read limit reached."));
            text.AppendLine(T(en,"Локальное наблюдение конфигурации. Аргументы действий скрыты. Доверие, безопасность и влияние задач не проверялись.",
                "Local configuration observation. Action arguments are omitted. Trust, safety and task impact were not evaluated."));
            foreach(var entry in result.Entries){text.AppendLine();text.Append(EntryReport(entry,en));}
            return text.ToString();
        }
    }

    internal sealed class ComScheduledStartupReader : IScheduledStartupReader
    {
        private object service;
        internal ComScheduledStartupReader()
        {
            var type=Type.GetTypeFromCLSID(new Guid("0f87369f-a4e5-4cfc-bd3e-73e6154572dd")); // CLSID_TaskScheduler
            if(type==null)throw new InvalidOperationException("Task Scheduler unavailable.");
            service=Activator.CreateInstance(type);
            try{((dynamic)service).Connect();}catch{Dispose();throw;}
        }
        private static void Release(object item)
        {
            if(item!=null&&Marshal.IsComObject(item))Marshal.ReleaseComObject(item);
        }
        private static object Property(Func<object> read,TaskRaw raw)
        {
            try{return read();}catch(Exception){raw.Incomplete=true;return null;}
        }
        private static DateTime? RunTime(object value)
        {
            if(!(value is DateTime))return null;
            DateTime date=(DateTime)value;
            return date.Year<1901?null:(DateTime?)DateTime.SpecifyKind(date,DateTimeKind.Unspecified);
        }
        private static int? State(object value){return value is int?(int?)value:null;}
        private static uint? ResultCode(object value)
        {
            if(value is int)return unchecked((uint)(int)value);
            if(value is uint)return (uint)value;
            return null;
        }
        public TaskFolderRead ReadFolder(string path,int tasksLeft,int foldersLeft,int xmlLeft,CancellationToken cancellation,Func<bool> expired)
        {
            cancellation.ThrowIfCancellationRequested();
            var result=new TaskFolderRead();
            object folder=null,collection=null;
            try{
                folder=((dynamic)service).GetFolder(path);
                try{
                    collection=((dynamic)folder).GetTasks(1);
                    int count=(int)((dynamic)collection).Count;
                    for(int index=1;index<=count;index++){
                        cancellation.ThrowIfCancellationRequested();
                        if(result.Tasks.Count>=tasksLeft||expired()||xmlLeft<=0){result.LimitReached=true;break;}
                        var raw=new TaskRaw();object task=null;
                        try{
                            task=((dynamic)collection).Item(index);
                            dynamic current=task;
                            raw.Name=Property(()=>current.Name,raw) as string;
                            raw.Path=Property(()=>current.Path,raw) as string;
                            raw.Xml=Property(()=>current.Xml,raw) as string;
                            if(raw.Xml!=null&&(raw.Xml.Length>ScheduledStartupTasks.MaxXml||raw.Xml.Length>xmlLeft)){
                                raw.Xml=null;raw.Incomplete=true;result.LimitReached=true;
                            }
                            if(raw.Xml!=null)xmlLeft-=raw.Xml.Length;
                            raw.Enabled=Property(()=>current.Enabled,raw) as bool?;
                            raw.State=State(Property(()=>current.State,raw));
                            raw.LastRun=RunTime(Property(()=>current.LastRunTime,raw));
                            raw.NextRun=RunTime(Property(()=>current.NextRunTime,raw));
                            raw.LastResult=ResultCode(Property(()=>current.LastTaskResult,raw));
                        }catch(Exception){raw.Incomplete=true;}
                        finally{Release(task);}
                        result.Tasks.Add(raw);
                    }
                }catch(OperationCanceledException){throw;}
                catch(Exception){result.Incomplete=true;}
                finally{Release(collection);collection=null;}
                cancellation.ThrowIfCancellationRequested();
                try{
                    collection=((dynamic)folder).GetFolders(0);
                    int count=(int)((dynamic)collection).Count;
                    for(int index=1;index<=count;index++){
                        cancellation.ThrowIfCancellationRequested();
                        if(result.Children.Count>=foldersLeft||expired()){result.LimitReached=true;break;}
                        object child=null;
                        try{
                            child=((dynamic)collection).Item(index);
                            result.Children.Add((string)((dynamic)child).Path);
                        }catch(Exception){result.Incomplete=true;}
                        finally{Release(child);}
                    }
                }catch(OperationCanceledException){throw;}
                catch(Exception){result.Incomplete=true;}
                finally{Release(collection);collection=null;}
            }finally{Release(folder);}
            return result;
        }
        public void Dispose(){Release(service);service=null;}
    }
}
