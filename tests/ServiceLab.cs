using System;
using System.Linq;
using Wsm;

internal static class ServiceLab
{
    private static ServiceEntry Fixture(string name,string marker)
    {
        var entry=ServiceManager.List().Single(s=>s.Name==name);
        if(entry.DisplayName!=marker || entry.Configuration==null || entry.Configuration.DisplayName!=marker ||
            entry.State!="Stopped" || !entry.Supported || entry.Dependents==null || entry.Dependents.Length!=0)
            throw new InvalidOperationException("Unexpected service fixture identity or status.");
        return entry;
    }

    private static void Check(bool value,string message)
    {
        if(!value)throw new InvalidOperationException(message);
        Console.WriteLine("PASS hosted service round-trip: "+message);
    }

    public static int Main(string[] args)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            args.Length!=2 || !args[1].StartsWith("Winquora CI fixture ",StringComparison.Ordinal) || !ServiceManager.Administrator)
            return 2;
        string name=args[0],marker=args[1];
        var initial=Fixture(name,marker);
        if(initial.Backup!=null || initial.Configuration.Mode!=ServiceStartupMode.Manual)
            throw new InvalidOperationException("Fixture must have manual startup and no existing backup.");
        try
        {
            ServiceManager.Apply(initial.Configuration,ServiceStartupMode.Disabled,true);
            var changed=Fixture(name,marker);
            Check(changed.Configuration.Mode==ServiceStartupMode.Disabled,"native startup change readback");
            Check(changed.Backup!=null&&changed.Backup.Original.Mode==ServiceStartupMode.Manual&&changed.BackupStatus=="Changed","durable original configuration and rollback availability");
            ServiceManager.Restore(changed.Backup,true);
            var restored=Fixture(name,marker);
            Check(restored.Configuration.Mode==ServiceStartupMode.Manual&&restored.Backup==null,"original startup type restored and journal finalized");
            Check(restored.Configuration.BinaryPath==initial.Configuration.BinaryPath&&restored.Configuration.Account==initial.Configuration.Account&&
                restored.Configuration.Dependencies.SequenceEqual(initial.Configuration.Dependencies)&&restored.Configuration.Delayed==initial.Configuration.Delayed,
                "service identity and other startup configuration unchanged");
            return 0;
        }
        finally
        {
            var current=Fixture(name,marker);
            if(current.Backup!=null&&current.BackupStatus!="Conflict")ServiceManager.Restore(current.Backup,true);
        }
    }
}
