using System;
using System.Linq;
using System.Threading;
using Wsm;

internal static class ScheduledStartupTaskLab
{
    private static void Check(bool condition,string label)
    {
        if(!condition)throw new InvalidOperationException(label);
        Console.WriteLine("PASS hosted scheduled startup: "+label);
    }
    public static int Main(string[] args)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            args.Length!=3||!args[0].StartsWith("\\Winquora CI startup task ",StringComparison.Ordinal)||
            !args[2].StartsWith("WinquoraFixtureArgument",StringComparison.Ordinal))return 2;
        var inventory=ScheduledStartupTasks.Read(CancellationToken.None);
        Check(inventory.Status==ScheduledStartupStatus.Complete||inventory.Status==ScheduledStartupStatus.Partial,
            "native read yielded an available inventory");
        var matches=inventory.Entries.Where(entry=>entry.Path==args[0]).ToArray();
        Check(matches.Length==1,"exact uniquely named hidden fixture observed");
        var task=matches[0];
        Check(task.Classification==ScheduledStartupClassification.BootOrLogon&&task.Enabled==false&&
            task.State==1&&task.Name==args[0].Substring(1),"disabled logon task and exact task identity");
        Check(task.Triggers.Length==1&&task.Triggers[0].Kind=="LogonTrigger"&&task.Triggers[0].Enabled==true&&
            task.Triggers[0].LogonUser==ScheduledTaskPrincipal.CurrentUser,"exact user logon trigger classified");
        Check(task.Principal==ScheduledTaskPrincipal.CurrentUser&&task.RunLevel=="LeastPrivilege","current user least-privilege principal");
        Check(task.Actions.Length==1&&task.Actions[0].Kind=="Exec"&&task.Actions[0].ExecPath==args[1],
            "exact executable path observed without running it");
        Check(!ScheduledStartupTasks.EntryReport(task,true).Contains(args[2])&&
            !ScheduledStartupTasks.EntryReport(task,false).Contains(args[2])&&
            !ScheduledStartupTasks.Report(inventory,true).Contains(args[2]),"raw synthetic argument absent from all reports");
        return 0;
    }
}
