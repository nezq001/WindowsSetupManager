using System;
using System.Collections.Generic;
using System.Threading;
using Wsm;

internal static class ScheduledStartupTasksTests
{
    private const string Sid="S-1-5-21-10-20-30-1001";
    private sealed class Reader : IScheduledStartupReader
    {
        internal readonly Dictionary<string,TaskFolderRead> Folders=new Dictionary<string,TaskFolderRead>(StringComparer.OrdinalIgnoreCase);
        internal int Calls;
        internal Action OnRead;
        public TaskFolderRead ReadFolder(string path,int tasksLeft,int foldersLeft,int xmlLeft,CancellationToken cancellation,Func<bool> expired)
        {
            Calls++;if(OnRead!=null)OnRead();return Folders[path];
        }
        public void Dispose(){}
    }
    private static void Check(bool ok,string name)
    {
        if(!ok)throw new InvalidOperationException(name);
        Console.WriteLine("PASS scheduled startup tasks: "+name);
    }
    private static string Xml(string triggers,string principal,string actions)
    {
        return "<Task xmlns='http://schemas.microsoft.com/windows/2004/02/mit/task'><Triggers>"+triggers+
            "</Triggers><Principals><Principal>"+principal+"</Principal></Principals><Actions>"+actions+"</Actions></Task>";
    }
    private static TaskRaw Raw(string path,string xml)
    {
        return new TaskRaw{Path=path,Name=path.Substring(path.LastIndexOf('\\')+1),Xml=xml,Enabled=true,State=3,
            LastRun=new DateTime(2026,12,24,1,0,0),LastResult=0x80070005};
    }
    internal static void Run()
    {
        var xml=Xml("<BootTrigger><Enabled>false</Enabled></BootTrigger><LogonTrigger><UserId>"+Sid+"</UserId></LogonTrigger>",
            "<UserId>"+Sid+"</UserId><RunLevel>HighestAvailable</RunLevel>",
            @"<Exec><Command>C:\Program Files\Fixture\app.exe</Command><Arguments>secret argument</Arguments></Exec><ComHandler><ClassId>ignored</ClassId></ComHandler>");
        var raw=Raw(@"\Startup",xml);
        var entry=ScheduledStartupTasks.Parse(raw,Sid,@"Fixture\User");
        Check(entry.Classification==ScheduledStartupClassification.BootOrLogon&&entry.Triggers.Length==2&&entry.Triggers[0].Enabled==false&&
            entry.Triggers[1].Enabled==true&&entry.Triggers[1].LogonUser==ScheduledTaskPrincipal.CurrentUser&&
            entry.Principal==ScheduledTaskPrincipal.CurrentUser&&entry.RunLevel=="HighestAvailable", "exact startup triggers, default enabled, current SID, runlevel");
        Check(entry.Path==@"\Startup"&&entry.Name=="Startup"&&entry.Actions.Length==2&&
            entry.Actions[0].ExecPath==@"C:\Program Files\Fixture\app.exe"&&entry.Actions[1].ExecPath==null&&
            entry.LastResult==0x80070005,"exact path, action types and last result");
        var report=ScheduledStartupTasks.EntryReport(entry,true);
        Check(!report.Contains("secret argument")&&!report.Contains("ignored")&&report.Contains("0x80070005")&&
            ScheduledStartupTasks.EntryReport(entry,false).Contains("Триггеры"),"report omits arguments and non-Exec payloads");
        var other=Raw(@"\Other",Xml("<CalendarTrigger/>","<UserId>S-1-5-18</UserId>","<Exec><Command>app.exe</Command></Exec>"));
        var parsed=ScheduledStartupTasks.Parse(other,Sid,"Fixture");
        Check(parsed.Classification==ScheduledStartupClassification.Other&&parsed.Principal==ScheduledTaskPrincipal.System&&parsed.RunLevel=="LeastPrivilege",
            "non-startup trigger and system principal");
        var unresolved=Raw(@"\Unknown",Xml("<LogonTrigger/>","<GroupId>BUILTIN\\Users</GroupId>","<Exec><Command>app.exe</Command></Exec>"));
        parsed=ScheduledStartupTasks.Parse(unresolved,Sid,"Fixture");
        Check(parsed.Principal==ScheduledTaskPrincipal.Group&&parsed.Triggers[0].LogonUser==ScheduledTaskPrincipal.Unknown,"group and unspecified trigger account classified safely");
        var dtd=Raw(@"\Dtd","<!DOCTYPE Task [<!ENTITY x SYSTEM 'file:///C:/secret.txt'>]>"+xml);
        Check(ScheduledStartupTasks.Parse(dtd,Sid,"Fixture").Classification==ScheduledStartupClassification.Unclassified,"DTD external entity rejected");
        var duplicate=Raw(@"\Dup",Xml("<BootTrigger><Enabled>true</Enabled><Enabled>false</Enabled></BootTrigger>","<UserId>"+Sid+"</UserId>",""));
        Check(ScheduledStartupTasks.Parse(duplicate,Sid,"Fixture").Classification==ScheduledStartupClassification.Unclassified,"duplicate semantic field rejected");
        var unknown=Raw(@"\UnknownKind",Xml("<CustomTrigger/>","<UserId>"+Sid+"</UserId>",""));
        Check(ScheduledStartupTasks.Parse(unknown,Sid,"Fixture").Classification==ScheduledStartupClassification.Unclassified,"unknown trigger cannot imply no startup");
        var badExec=Raw(@"\Unsafe",Xml("<BootTrigger/>","<UserId>"+Sid+"</UserId>","<Exec><Command>app.exe --secret hello</Command></Exec>"));
        Check(ScheduledStartupTasks.Parse(badExec,Sid,"Fixture").Actions[0].ExecPath==null,"ambiguous command path omitted");
        var deep=Raw(@"\Deep","<x>"+new string(' ',1)+String.Concat(System.Linq.Enumerable.Repeat("<x>",64))+
            String.Concat(System.Linq.Enumerable.Repeat("</x>",64))+"</x>");
        Check(ScheduledStartupTasks.Parse(deep,Sid,"Fixture").Classification==ScheduledStartupClassification.Unclassified&&
            ScheduledStartupTasks.Parse(Raw(@"\Big",new string('x',ScheduledStartupTasks.MaxXml+1)),Sid,"Fixture").Incomplete,"depth and XML size bounded");
        var reader=new Reader();
        var root=new TaskFolderRead();root.Tasks.Add(raw);root.Tasks.Add(other);root.Tasks.Add(Raw(@"\Bad",null));
        root.Children.Add(@"\Custom");root.Children.Add(@"\Denied");
        var custom=new TaskFolderRead();custom.Tasks.Add(Raw(@"\Custom\Task",xml));
        reader.Folders.Add("\\",root);reader.Folders.Add(@"\Custom",custom);
        var result=ScheduledStartupTasks.ReadCore(()=>reader,Sid,"Fixture",CancellationToken.None,10,10,1000000,TimeSpan.FromSeconds(10));
        Check(result.Status==ScheduledStartupStatus.Partial&&result.FoldersReviewed==3&&result.TasksReviewed==4&&result.OtherTasks==1&&
            result.Entries.Length==3&&result.UnclassifiedTasks==1&&result.InaccessibleFolders==1,"bounded inventory preserves startup and unclassified rows, independent folder failure");
        result=ScheduledStartupTasks.ReadCore(()=>reader,Sid,"Fixture",CancellationToken.None,1,2,1000000,TimeSpan.FromSeconds(10));
        Check(result.LimitReached&&result.TasksReviewed==2&&result.FoldersReviewed==1,"global task and folder bounds");
        result=ScheduledStartupTasks.ReadCore(()=>reader,Sid,"Fixture",CancellationToken.None,10,10,16,TimeSpan.FromSeconds(10));
        Check(result.LimitReached&&result.UnclassifiedTasks>0,"aggregate XML budget");
        using(var cancellation=new CancellationTokenSource()){
            cancellation.Cancel();int created=0;
            result=ScheduledStartupTasks.ReadCore(()=>{created++;return reader;},Sid,"Fixture",cancellation.Token,10,10,1000000,TimeSpan.FromSeconds(10));
            Check(result.Status==ScheduledStartupStatus.Cancelled&&created==0,"prior cancellation avoids COM provider");
        }
        using(var cancellation=new CancellationTokenSource()){
            reader.OnRead=()=>cancellation.Cancel();
            result=ScheduledStartupTasks.ReadCore(()=>reader,Sid,"Fixture",cancellation.Token,10,10,1000000,TimeSpan.FromSeconds(10));
            Check(result.Status==ScheduledStartupStatus.Cancelled,"cancellation during folder read");
        }
        Check(ScheduledStartupTasks.ReadCore(()=>{throw new InvalidOperationException();},Sid,"Fixture",CancellationToken.None,
            10,10,1000000,TimeSpan.FromSeconds(10)).Status==ScheduledStartupStatus.Unavailable,"provider construction failure");
    }
}
