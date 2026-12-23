using System;
using System.Linq;
using System.ServiceProcess;
using Wsm;

internal static class ServiceLab
{
    private static ServiceEntry Fixture(string name,string marker,string binary)
    {
        var entry=ServiceManager.List().Single(s=>s.Name==name);
        if(entry.DisplayName!=marker || entry.Configuration==null || entry.Configuration.DisplayName!=marker ||
            entry.Configuration.BinaryPath!=binary || !entry.Supported || entry.Dependents==null ||
            entry.Dependents.Length!=0 || entry.Configuration.Dependencies.Length!=0 ||
            entry.RuntimeObservation==null || entry.Configuration.ServiceType!=0x10)
            throw new InvalidOperationException("Unexpected service fixture identity.");
        return entry;
    }

    private static void Check(bool value,string message)
    {
        if(!value)throw new InvalidOperationException(message);
        Console.WriteLine("PASS hosted service round-trip: "+message);
    }
    private static void Reject(Action operation,string message)
    {
        try{operation();}
        catch(InvalidOperationException){Check(true,message);return;}
        throw new InvalidOperationException("Accepted: "+message);
    }

    public static int Main(string[] args)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            args.Length!=3 || !args[1].StartsWith("Winquora CI fixture ",StringComparison.Ordinal) || !ServiceManager.Administrator)
            return 2;
        string name=args[0],marker=args[1],binary="\""+args[2]+"\" "+name;
        var initial=Fixture(name,marker,binary);
        if(initial.Backup!=null || initial.RuntimeBackup!=null || initial.State!="Stopped" ||
            initial.Configuration.Mode!=ServiceStartupMode.Manual)
            throw new InvalidOperationException("Fixture must be stopped with manual startup and no existing backup.");
        try
        {
            ServiceManager.Apply(initial.Configuration,ServiceStartupMode.Disabled,true);
            var changed=Fixture(name,marker,binary);
            Check(changed.Configuration.Mode==ServiceStartupMode.Disabled,"native startup change readback");
            Check(changed.Backup!=null&&changed.Backup.Version==2&&changed.Backup.VerifiedTarget&&
                changed.Backup.Original.Mode==ServiceStartupMode.Manual&&changed.BackupStatus=="Changed","durable original configuration and verified target");
            ServiceManager.Restore(changed.Backup,changed.Configuration,ServiceRestoreIntent.ReverseVerifiedTarget,true);
            var restored=Fixture(name,marker,binary);
            Check(restored.Configuration.Mode==ServiceStartupMode.Manual&&restored.Backup==null,"original startup type restored and journal finalized");
            Check(restored.Configuration.BinaryPath==initial.Configuration.BinaryPath&&restored.Configuration.Account==initial.Configuration.Account&&
                restored.Configuration.Dependencies.SequenceEqual(initial.Configuration.Dependencies)&&restored.Configuration.Delayed==initial.Configuration.Delayed,
                "service identity and other startup configuration preserved");

            ServiceManager.Apply(restored.Configuration,ServiceStartupMode.Automatic,true);
            var startupPending=Fixture(name,marker,binary);
            Reject(()=>ServiceRuntimeManager.Apply(startupPending.Configuration,startupPending.RuntimeObservation,ServiceRuntimeState.Running,true),
                "startup backup blocks native runtime changes");
            Check(Fixture(name,marker,binary).State=="Stopped","startup interlock leaves fixture stopped");
            ServiceManager.Restore(startupPending.Backup,startupPending.Configuration,ServiceRestoreIntent.ReverseVerifiedTarget,true);

            var beforeStart=Fixture(name,marker,binary);
            ServiceRuntimeManager.Apply(beforeStart.Configuration,beforeStart.RuntimeObservation,ServiceRuntimeState.Running,true);
            var started=Fixture(name,marker,binary);
            Check(started.State=="Running"&&started.RuntimeBackup!=null&&started.RuntimeBackupStatus=="Changed"&&
                started.RuntimeBackup.Original.State==ServiceRuntimeState.Stopped&&started.RuntimeBackup.VerifiedTarget!=null&&
                started.RuntimeBackup.VerifiedTarget.ProcessId!=0&&started.RuntimeBackup.VerifiedTarget.ProcessCreationFileTime>0,
                "native StartServiceW, running observation and durable runtime backup");
            Reject(()=>ServiceManager.Apply(started.Configuration,ServiceStartupMode.Automatic,true),"runtime backup blocks native startup-mode changes");
            Check(Fixture(name,marker,binary).Configuration.Mode==ServiceStartupMode.Manual,"runtime interlock preserves startup mode");
            ServiceRuntimeManager.Restore(started.RuntimeBackup,started.Configuration,started.RuntimeObservation,ServiceRestoreIntent.ReverseVerifiedTarget,true);
            var afterStartUndo=Fixture(name,marker,binary);
            Check(afterStartUndo.State=="Stopped"&&afterStartUndo.RuntimeBackup==null,"native ControlService STOP rolls back a start");

            // Establish a running baseline in disposable SCM independently of
            // Winquora's journal so the Stop + rollback path can be exercised.
            using(var controller=new ServiceController(name)){
                if(controller.DisplayName!=marker || controller.Status!=ServiceControllerStatus.Stopped ||
                    controller.DependentServices.Length!=0)
                    throw new InvalidOperationException("Fixture changed before baseline start.");
                controller.Start();
                controller.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(25));
            }
            var beforeStop=Fixture(name,marker,binary);
            ServiceRuntimeManager.Apply(beforeStop.Configuration,beforeStop.RuntimeObservation,ServiceRuntimeState.Stopped,true);
            var stopped=Fixture(name,marker,binary);
            Check(stopped.State=="Stopped"&&stopped.RuntimeBackup!=null&&stopped.RuntimeBackupStatus=="Changed"&&
                stopped.RuntimeBackup.Original.State==ServiceRuntimeState.Running,"native ControlService STOP and durable original running state");
            ServiceRuntimeManager.Restore(stopped.RuntimeBackup,stopped.Configuration,stopped.RuntimeObservation,ServiceRestoreIntent.ReverseVerifiedTarget,true);
            var afterStopUndo=Fixture(name,marker,binary);
            Check(afterStopUndo.State=="Running"&&afterStopUndo.RuntimeBackup==null&&afterStopUndo.Backup==null&&
                afterStopUndo.Configuration.Mode==ServiceStartupMode.Manual,"native StartServiceW rolls back a stop without changing startup settings");
            return 0;
        }
        finally
        {
            var current=Fixture(name,marker,binary);
            if(current.RuntimeBackup!=null&&(current.RuntimeBackupStatus=="Changed"||current.RuntimeBackupStatus=="Original")){
                var intent=current.RuntimeBackupStatus=="Original"?ServiceRestoreIntent.FinalizeOriginal:ServiceRestoreIntent.ReverseVerifiedTarget;
                ServiceRuntimeManager.Restore(current.RuntimeBackup,current.Configuration,current.RuntimeObservation,intent,true);
                current=Fixture(name,marker,binary);
            }
            if(current.Backup!=null&&current.RuntimeBackup==null&&(current.BackupStatus=="Original"||current.BackupStatus=="Changed")){
                var intent=current.BackupStatus=="Original"?ServiceRestoreIntent.FinalizeOriginal:ServiceRestoreIntent.ReverseVerifiedTarget;
                ServiceManager.Restore(current.Backup,current.Configuration,intent,true);
            }
        }
    }
}
