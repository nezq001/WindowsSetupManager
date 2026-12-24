using System;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct FixtureTriggerInfo { internal uint Count; internal IntPtr Triggers, Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FixtureTrigger { internal uint Type, Action; internal IntPtr Subtype; internal uint DataCount; internal IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FixtureFailureActions { internal uint ResetSeconds; internal IntPtr RebootMessage, Command; internal uint Count; internal IntPtr Actions; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FixtureFailureAction { internal uint Type, Delay; }
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern IntPtr OpenSCManagerW(string machine,string database,uint access);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern IntPtr OpenServiceW(IntPtr manager,string name,uint access);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeServiceConfig2W(IntPtr service,uint level,ref FixtureTriggerInfo info);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true,EntryPoint="ChangeServiceConfig2W")]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeFixtureFailurePolicy(IntPtr service,uint level,ref FixtureFailureActions info);
    [DllImport("advapi32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    private static void VerifyFailurePolicyFixture(string name,string marker,string binary)
    {
        var entry=Fixture(name,marker,binary);
        Check(entry.State=="Stopped"&&entry.Configuration.Mode==ServiceStartupMode.Manual&&entry.Backup==null&&entry.RuntimeBackup==null,
            "failure-policy fixture is the exact stopped unjournaled inert service");
        var before=ServiceFailureOverview.Read(name,System.Threading.CancellationToken.None);
        Check(before.Status==ServiceFailureReadStatus.Available&&before.Policy!=null&&before.Policy.Actions.Length==0&&
            !before.Policy.CommandPresent&&!before.Policy.RebootMessagePresent&&before.NonCrashFailures==false,
            "native default failure policy and non-crash flag read from new disposable service");
        IntPtr manager=IntPtr.Zero,service=IntPtr.Zero,actions=IntPtr.Zero;
        bool configured=false;
        try{
            manager=OpenSCManagerW(null,null,1);
            if(manager==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
            service=OpenServiceW(manager,name,2|0x10); // SERVICE_CHANGE_CONFIG and SERVICE_START permission required for restart action.
            if(service==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
            int actionSize=Marshal.SizeOf(typeof(FixtureFailureAction));
            actions=Marshal.AllocHGlobal(2*actionSize);
            Marshal.StructureToPtr(new FixtureFailureAction{Type=1,Delay=1500},actions,false);
            Marshal.StructureToPtr(new FixtureFailureAction{Type=0,Delay=0},IntPtr.Add(actions,actionSize),false);
            var configuredPolicy=new FixtureFailureActions{ResetSeconds=3600,Count=2,Actions=actions};
            if(!ChangeFixtureFailurePolicy(service,2,ref configuredPolicy))throw new Win32Exception(Marshal.GetLastWin32Error());
            configured=true;
            var observed=ServiceFailureOverview.Read(name,System.Threading.CancellationToken.None);
            Check(observed.Status==ServiceFailureReadStatus.Available&&observed.Policy.ResetSeconds==3600&&observed.Policy.Actions.Length==2&&
                observed.Policy.Actions[0].Type==1&&observed.Policy.Actions[0].DelayMilliseconds==1500&&
                observed.Policy.Actions[1].Type==0&&observed.Policy.Actions[1].DelayMilliseconds==0&&
                !observed.Policy.CommandPresent&&!observed.Policy.RebootMessagePresent&&observed.NonCrashFailures==false,
                "native SCM returns exact ordered restart and no-action entries, delay, reset period and separate failure flag");
            Check(Fixture(name,marker,binary).State=="Stopped","reading failure policy leaves disposable service stopped");
        }finally{
            try{
                if(configured){
                    // A non-null action pointer with zero count requests clearing the action list.
                    var clear=new FixtureFailureActions{ResetSeconds=before.Policy.ResetSeconds,Count=0,Actions=actions};
                    if(!ChangeFixtureFailurePolicy(service,2,ref clear))throw new Win32Exception(Marshal.GetLastWin32Error());
                }
            }finally{
                if(actions!=IntPtr.Zero)Marshal.FreeHGlobal(actions);
                if(service!=IntPtr.Zero)CloseServiceHandle(service);
                if(manager!=IntPtr.Zero)CloseServiceHandle(manager);
            }
        }
        var after=ServiceFailureOverview.Read(name,System.Threading.CancellationToken.None);
        Check(after.Status==ServiceFailureReadStatus.Available&&after.Policy.Actions.Length==0&&after.Policy.ResetSeconds==before.Policy.ResetSeconds&&
            !after.Policy.CommandPresent&&!after.Policy.RebootMessagePresent&&after.NonCrashFailures==false&&Fixture(name,marker,binary).State=="Stopped",
            "disposable failure policy restored to original empty configuration");
    }

    private static void VerifyTriggerFixture(string name,string marker,string binary)
    {
        var before=Fixture(name,marker,binary);
        Check(before.State=="Stopped"&&before.Configuration.Mode==ServiceStartupMode.Manual&&before.Backup==null&&before.RuntimeBackup==null,
            "trigger fixture mutation authorized only for inert unjournaled disposable service");
        var empty=ServiceTriggerOverview.Read(name,System.Threading.CancellationToken.None);
        Check(empty.Status==ServiceTriggerReadStatus.Available&&empty.Records.Length==0,"fresh inert fixture returns an available empty trigger configuration");
        IntPtr manager=IntPtr.Zero,service=IntPtr.Zero,guidPointer=IntPtr.Zero,triggerPointer=IntPtr.Zero;
        bool created=false;
        Guid subtype=Guid.NewGuid(); // Synthetic ETW provider with no emitter.
        try{
            manager=OpenSCManagerW(null,null,1);
            if(manager==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
            service=OpenServiceW(manager,name,2); // Fixture-only SERVICE_CHANGE_CONFIG.
            if(service==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
            guidPointer=Marshal.AllocHGlobal(16);
            triggerPointer=Marshal.AllocHGlobal(Marshal.SizeOf(typeof(FixtureTrigger)));
            Marshal.StructureToPtr(subtype,guidPointer,false);
            Marshal.StructureToPtr(new FixtureTrigger{Type=20,Action=1,Subtype=guidPointer},triggerPointer,false);
            var info=new FixtureTriggerInfo{Count=1,Triggers=triggerPointer};
            if(!ChangeServiceConfig2W(service,8,ref info))throw new Win32Exception(Marshal.GetLastWin32Error());
            created=true;
            var actual=ServiceTriggerOverview.Read(name,System.Threading.CancellationToken.None);
            Check(actual.Status==ServiceTriggerReadStatus.Available&&actual.Records.Length==1&&actual.Records[0].Action==1&&
                actual.Records[0].Type==20&&actual.Records[0].Subtype==subtype&&actual.Records[0].DataItemCount==0,
                "native SCM trigger inspection returns exact action, event type, synthetic subtype and data count");
            Check(Fixture(name,marker,binary).State=="Stopped","reading the synthetic trigger leaves service stopped");
        }finally{
            try{
                if(created){
                    var clear=new FixtureTriggerInfo();
                    if(!ChangeServiceConfig2W(service,8,ref clear))throw new Win32Exception(Marshal.GetLastWin32Error());
                }
            }finally{
                if(triggerPointer!=IntPtr.Zero)Marshal.FreeHGlobal(triggerPointer);
                if(guidPointer!=IntPtr.Zero)Marshal.FreeHGlobal(guidPointer);
                if(service!=IntPtr.Zero)CloseServiceHandle(service);
                if(manager!=IntPtr.Zero)CloseServiceHandle(manager);
            }
        }
        var cleared=ServiceTriggerOverview.Read(name,System.Threading.CancellationToken.None);
        Check(cleared.Status==ServiceTriggerReadStatus.Available&&cleared.Records.Length==0&&Fixture(name,marker,binary).State=="Stopped",
            "disposable synthetic trigger removed and original fixture configuration restored");
    }

    private static void CheckRecoveryReview(ServiceEntry before,string name,string marker,string binary,
        ServiceRecoveryReviewStatus startup,ServiceRecoveryReviewStatus runtime)
    {
        var review=ServiceRecoveryReview.Read(name,System.Threading.CancellationToken.None);
        Check(!review.Cancelled&&review.Startup.Status==startup&&review.Runtime.Status==runtime,
            "native read-only recovery review: "+startup+" / "+runtime);
        var after=Fixture(name,marker,binary);
        Check(before.Configuration.Mode==after.Configuration.Mode&&before.State==after.State&&
            before.BackupStatus==after.BackupStatus&&before.RuntimeBackupStatus==after.RuntimeBackupStatus&&
            (before.Backup==null?after.Backup==null:after.Backup!=null&&before.Backup.Id==after.Backup.Id&&
                before.Backup.CreatedUtcTicks==after.Backup.CreatedUtcTicks&&before.Backup.RestorePending==after.Backup.RestorePending&&
                before.Backup.VerifiedTarget==after.Backup.VerifiedTarget)&&
            (before.RuntimeBackup==null?after.RuntimeBackup==null:after.RuntimeBackup!=null&&before.RuntimeBackup.Id==after.RuntimeBackup.Id&&
                before.RuntimeBackup.CreatedUtcTicks==after.RuntimeBackup.CreatedUtcTicks&&before.RuntimeBackup.RestorePending==after.RuntimeBackup.RestorePending)&&
            before.RuntimeObservation.ProcessId==after.RuntimeObservation.ProcessId&&
            before.RuntimeObservation.ProcessCreationFileTime==after.RuntimeObservation.ProcessCreationFileTime,
            "recovery review preserves fixture mode, runtime observation and recovery record metadata");
    }
    private static int CrossProcessPhase(string name,string marker,string binary,string phase)
    {
        var entry=Fixture(name,marker,binary);
        if(phase=="startup-apply"||phase=="runtime-apply"){
            if(entry.Backup!=null||entry.RuntimeBackup!=null||entry.State!="Stopped"||entry.Configuration.Mode!=ServiceStartupMode.Manual)
                throw new InvalidOperationException("Cross-process fixture did not have its expected original state.");
            if(phase=="startup-apply"){
                ServiceManager.Apply(entry.Configuration,ServiceStartupMode.Disabled,true);
                entry=Fixture(name,marker,binary);
                Check(entry.Configuration.Mode==ServiceStartupMode.Disabled&&entry.BackupStatus=="Changed"&&entry.Backup.CreatedUtcTicks.HasValue,
                    "startup change and timestamp retained when the applying process exits");
            }else{
                ServiceRuntimeManager.Apply(entry.Configuration,entry.RuntimeObservation,ServiceRuntimeState.Running,true);
                entry=Fixture(name,marker,binary);
                Check(entry.State=="Running"&&entry.RuntimeBackupStatus=="Changed"&&entry.RuntimeBackup.CreatedUtcTicks.HasValue,
                    "runtime change and timestamp retained when the applying process exits");
            }
            return 0;
        }
        if(phase=="startup-restore"){
            Check(entry.State=="Stopped"&&entry.Configuration.Mode==ServiceStartupMode.Disabled&&entry.Backup!=null&&
                entry.BackupStatus=="Changed"&&entry.Backup.CreatedUtc.HasValue&&entry.RuntimeBackup==null,
                "fresh process observes durable verified startup journal and exact creation time");
            ServiceManager.Restore(entry.Backup,entry.Configuration,ServiceRestoreIntent.ReverseVerifiedTarget,true);
        }else if(phase=="runtime-restore"){
            Check(entry.State=="Running"&&entry.Configuration.Mode==ServiceStartupMode.Manual&&entry.RuntimeBackup!=null&&
                entry.RuntimeBackupStatus=="Changed"&&entry.RuntimeBackup.CreatedUtc.HasValue&&entry.Backup==null,
                "fresh process observes durable verified runtime journal and exact creation time");
            ServiceRuntimeManager.Restore(entry.RuntimeBackup,entry.Configuration,entry.RuntimeObservation,ServiceRestoreIntent.ReverseVerifiedTarget,true);
        }else return 2;
        entry=Fixture(name,marker,binary);
        Check(entry.State=="Stopped"&&entry.Configuration.Mode==ServiceStartupMode.Manual&&entry.Backup==null&&entry.RuntimeBackup==null,
            "fresh process restores original service state and finalizes the saved journal");
        return 0;
    }

    public static int Main(string[] args)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            (args.Length!=3&&args.Length!=4) || !args[1].StartsWith("Winquora CI fixture ",StringComparison.Ordinal) || !ServiceManager.Administrator)
            return 2;
        string name=args[0],marker=args[1],binary="\""+args[2]+"\" "+name;
        if(args.Length==4)return CrossProcessPhase(name,marker,binary,args[3]);
        var initial=Fixture(name,marker,binary);
        if(initial.Backup!=null || initial.RuntimeBackup!=null || initial.State!="Stopped" ||
            initial.Configuration.Mode!=ServiceStartupMode.Manual)
            throw new InvalidOperationException("Fixture must be stopped with manual startup and no existing backup.");
        try
        {
            VerifyTriggerFixture(name,marker,binary);
            VerifyFailurePolicyFixture(name,marker,binary);
            ServiceManager.Apply(initial.Configuration,ServiceStartupMode.Disabled,true);
            var changed=Fixture(name,marker,binary);
            Check(changed.Configuration.Mode==ServiceStartupMode.Disabled,"native startup change readback");
            Check(changed.Backup!=null&&changed.Backup.Version==2&&changed.Backup.VerifiedTarget&&
                changed.Backup.Original.Mode==ServiceStartupMode.Manual&&changed.BackupStatus=="Changed","durable original configuration and verified target");
            Check(changed.Backup.CreatedUtcTicks.HasValue&&changed.Backup.CreatedUtc.HasValue&&
                changed.Backup.CreatedUtc.Value.Kind==DateTimeKind.Utc&&changed.Backup.CreatedUtc.Value.Ticks==changed.Backup.CreatedUtcTicks.Value,
                "startup journal retains exact UTC creation ticks");
            CheckRecoveryReview(changed,name,marker,binary,ServiceRecoveryReviewStatus.ReverseReviewable,ServiceRecoveryReviewStatus.NoRecord);
            ServiceManager.Restore(changed.Backup,changed.Configuration,ServiceRestoreIntent.ReverseVerifiedTarget,true);
            var restored=Fixture(name,marker,binary);
            Check(restored.Configuration.Mode==ServiceStartupMode.Manual&&restored.Backup==null,"original startup type restored and journal finalized");
            CheckRecoveryReview(restored,name,marker,binary,ServiceRecoveryReviewStatus.NoRecord,ServiceRecoveryReviewStatus.NoRecord);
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
            Check(started.RuntimeBackup.CreatedUtcTicks.HasValue&&started.RuntimeBackup.CreatedUtc.HasValue&&
                started.RuntimeBackup.CreatedUtc.Value.Kind==DateTimeKind.Utc&&started.RuntimeBackup.CreatedUtc.Value.Ticks==started.RuntimeBackup.CreatedUtcTicks.Value,
                "runtime journal retains exact UTC creation ticks");
            Reject(()=>ServiceManager.Apply(started.Configuration,ServiceStartupMode.Automatic,true),"runtime backup blocks native startup-mode changes");
            Check(Fixture(name,marker,binary).Configuration.Mode==ServiceStartupMode.Manual,"runtime interlock preserves startup mode");
            CheckRecoveryReview(started,name,marker,binary,ServiceRecoveryReviewStatus.NoRecord,ServiceRecoveryReviewStatus.ReverseReviewable);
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
            CheckRecoveryReview(stopped,name,marker,binary,ServiceRecoveryReviewStatus.NoRecord,ServiceRecoveryReviewStatus.ReverseReviewable);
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
