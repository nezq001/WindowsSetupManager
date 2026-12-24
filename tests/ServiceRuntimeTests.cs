using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using Wsm;

internal static class ServiceRuntimeTests
{
    private sealed class Store : IServiceRuntimeStore
    {
        internal ServiceRuntimeBackup Record;
        internal bool FailSave,LoseSave,FailVerify,LoseVerify,FailRemove,LoseRestoreIntent;
        internal Action AfterSave,BeforeLoad,AfterBeginRestore;
        public ServiceRuntimeBackup Load(string name){if(BeforeLoad!=null)BeforeLoad();return Record;}
        public void Save(ServiceRuntimeBackup backup)
        {
            if(FailSave)throw new IOException("Fixture backup write failed.");
            if(Record!=null)throw new InvalidOperationException("Fixture duplicate backup.");
            Record=LoseSave?null:backup;
            if(AfterSave!=null)AfterSave();
        }
        public void VerifyTarget(ServiceRuntimeBackup backup,ServiceRuntimeObservation observation)
        {
            if(FailVerify)throw new IOException("Fixture target verification write failed.");
            if(!backup.Matches(Record))throw new InvalidOperationException("Fixture backup changed.");
            if(!LoseVerify)Record=backup.WithVerifiedTarget(observation);
        }
        public void BeginRestore(ServiceRuntimeBackup backup)
        {
            if(!backup.Matches(Record))throw new InvalidOperationException("Fixture backup changed.");
            if(!LoseRestoreIntent)Record=backup.WithRestorePending();
            if(AfterBeginRestore!=null)AfterBeginRestore();
        }
        public void Remove(ServiceRuntimeBackup backup)
        {
            if(FailRemove)throw new IOException("Fixture journal finalization failed.");
            if(!backup.Matches(Record))throw new InvalidOperationException("Fixture backup changed.");
            Record=null;
        }
    }
    private sealed class StartupStore : IServiceBackupStore
    {
        internal ServiceBackup Record;
        public ServiceBackup Load(string name){return Record;}
        public void Save(ServiceBackup backup){Record=backup;}
        public void VerifyTarget(ServiceBackup backup){Record=backup.WithVerifiedTarget();}
        public void BeginRestore(ServiceBackup backup){Record=backup.WithRestorePending();}
        public void Remove(ServiceBackup backup){Record=null;}
    }
    private sealed class Service : IServiceRuntimeSession,IServiceConfiguration
    {
        internal ServiceSnapshot Configuration;
        internal ServiceRuntimeObservation Observation;
        internal string[] DependentsList=new string[0];
        internal int Transitions,ModeWrites;
        internal bool FailBeforeTransition,FailAfterTransition;
        internal Action BeforeTransition,AfterTransition,BeforeObserve;
        internal ServiceRuntimeObservation TransitionResult;
        public ServiceSnapshot Read(){return Configuration;}
        public string Description(){return "Fixture service";}
        public string[] Dependents(){return DependentsList;}
        public ServiceRuntimeObservation Observe(){if(BeforeObserve!=null)BeforeObserve();return Observation;}
        public void SetMode(ServiceStartupMode target){ModeWrites++;Configuration=Configuration.WithMode(target);}
        public void Transition(ServiceRuntimeState target)
        {
            if(BeforeTransition!=null)BeforeTransition();
            if(FailBeforeTransition)throw new IOException("Fixture interruption before control request.");
            Transitions++;
            Observation=TransitionResult??(target==ServiceRuntimeState.Running?Running((uint)(100+Transitions)):Stopped());
            if(AfterTransition!=null)AfterTransition();
            if(FailAfterTransition)throw new IOException("Fixture interruption after control request.");
        }
        public void Dispose(){}
    }
    private sealed class Backend : IServiceRuntimeBackend,IServiceBackend
    {
        internal readonly Dictionary<string,Service> Services=new Dictionary<string,Service>(StringComparer.OrdinalIgnoreCase);
        internal Service Target;
        internal Backend()
        {
            Target=new Service{Configuration=Configuration("MapsBroker",new[]{"RpcSs"}),Observation=Stopped()};
            Services.Add("MapsBroker",Target);
            Services.Add("RpcSs",new Service{Configuration=Configuration("RpcSs",new[]{"DcomLaunch"}),Observation=Running(1)});
            Services.Add("DcomLaunch",new Service{Configuration=Configuration("DcomLaunch",new string[0]),Observation=Running(2)});
        }
        public IServiceRuntimeSession OpenRuntime(string name,bool writable)
        {
            Service service;
            if(!Services.TryGetValue(name,out service))throw new InvalidOperationException("Fixture service missing: "+name);
            if(writable&&service!=Target)throw new InvalidOperationException("Dependency received writable access.");
            return service;
        }
        public IServiceConfiguration Open(string name,bool writable){return Services[name];}
    }

    private static ServiceSnapshot Configuration(string name,string[] dependencies)
    {
        return new ServiceSnapshot{Name=name,DisplayName="Fixture "+name,BinaryPath=@"C:\Windows\fixture.exe",
            Account="LocalSystem",LoadGroup="",Dependencies=dependencies,ServiceType=0x10,
            Mode=ServiceStartupMode.Manual,ErrorControl=1};
    }
    private static ServiceRuntimeObservation Stopped(){return new ServiceRuntimeObservation{State=ServiceRuntimeState.Stopped};}
    private static ServiceRuntimeObservation Running(uint pid){return new ServiceRuntimeObservation{State=ServiceRuntimeState.Running,
        CanStop=true,ProcessId=pid,ProcessCreationFileTime=1000+pid};}
    private static bool NoStartup(string name){return false;}
    private static void Check(bool value,string name)
    {
        if(!value)throw new InvalidOperationException(name);
        Console.WriteLine("PASS service runtime: "+name);
    }
    private static void Reject(Action action,string name)
    {
        try{action();}
        catch(InvalidOperationException){Console.WriteLine("PASS service runtime: "+name);return;}
        catch(InvalidDataException){Console.WriteLine("PASS service runtime: "+name);return;}
        catch(IOException){Console.WriteLine("PASS service runtime: "+name);return;}
        catch(TimeoutException){Console.WriteLine("PASS service runtime: "+name);return;}
        throw new InvalidOperationException("Accepted: "+name);
    }
    private static void Cancelled(Action action,string name)
    {
        try{action();}
        catch(OperationCanceledException){Console.WriteLine("PASS service runtime: "+name);return;}
        throw new InvalidOperationException("Cancellation ignored: "+name);
    }
    private static void Apply(Backend backend,Store store,ServiceRuntimeObservation observation,ServiceRuntimeState target)
    {
        ServiceRuntimeManager.ApplyCore(backend,store,NoStartup,backend.Target.Configuration,observation,target,TimeSpan.Zero);
    }
    private static void Restore(Backend backend,Store store)
    {
        var intent=Status(backend,store)=="Original"?ServiceRestoreIntent.FinalizeOriginal:ServiceRestoreIntent.ReverseVerifiedTarget;
        ServiceRuntimeManager.RestoreCore(backend,store,NoStartup,store.Record,backend.Target.Configuration,
            backend.Target.Observation,intent,TimeSpan.Zero);
    }
    private static string Status(Backend backend,Store store)
    {
        return ServiceRuntimeManager.RecoveryStatus(store.Record,backend.Target.Configuration,backend.Target.Observation);
    }

    internal static void Run()
    {
        var backend=new Backend();
        var store=new Store();
        var service=backend.Target;
        var original=service.Configuration;
        var stopped=service.Observation;
        var running=Running(4);
        var invalid=Configuration("WinDefend",new string[0]);
        Reject(()=>ServiceRuntimeManager.ApplyCore(backend,store,NoStartup,invalid,stopped,ServiceRuntimeState.Running,TimeSpan.Zero),"non-allowlisted service refused");
        invalid=Configuration("MapsBroker_12345",new string[0]);
        Reject(()=>ServiceRuntimeManager.ApplyCore(backend,store,NoStartup,invalid,stopped,ServiceRuntimeState.Running,TimeSpan.Zero),"per-user service refused");
        invalid=Configuration("MapsBroker",new string[0]);invalid.ServiceType=1;
        Reject(()=>ServiceRuntimeManager.ApplyCore(backend,store,NoStartup,invalid,stopped,ServiceRuntimeState.Running,TimeSpan.Zero),"driver service refused");
        service.Configuration=original.WithMode(ServiceStartupMode.Disabled);
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"disabled service refused");
        service.Configuration=Configuration("MapsBroker",new[]{"RpcSs"});service.Configuration.LoadGroup="Fixture group";
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"load-order group membership refused");
        service.Configuration=Configuration("MapsBroker",new[]{"+Fixture group"});
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"group dependency refused");
        service.Configuration=original;
        service.DependentsList=new[]{"FixtureDependent"};
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"start with dependent refused because rollback may require stop");
        service.Observation=running;
        Reject(()=>Apply(backend,store,running,ServiceRuntimeState.Stopped),"stop with dependent refused");
        service.DependentsList=new string[0];
        backend.Services["DcomLaunch"].Observation=Stopped();
        Reject(()=>Apply(backend,store,running,ServiceRuntimeState.Stopped),"stop refused when a transitive dependency is unavailable for rollback");
        service.Observation=stopped;
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"start refused when a transitive dependency is stopped");
        backend.Services["DcomLaunch"].Observation=Running(2);
        backend.Services["RpcSs"].Configuration=Configuration("RpcSs",new[]{"Missing"});
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"missing dependency refused");
        backend.Services["RpcSs"].Configuration=Configuration("RpcSs",new[]{"DcomLaunch"});
        backend.Services["DcomLaunch"].Configuration=Configuration("DcomLaunch",new[]{"MapsBroker"});
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"cyclic dependency back to selected service refused");
        backend.Services["DcomLaunch"].Configuration=Configuration("DcomLaunch",new[]{"RpcSs"});
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"cyclic transitive dependency refused");
        backend.Services["DcomLaunch"].Configuration=Configuration("DcomLaunch",new string[0]);
        int dependencyReads=0;
        backend.Services["RpcSs"].BeforeObserve=()=>{
            if(++dependencyReads==2)backend.Services["RpcSs"].Observation=Stopped();
        };
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"direct dependency rechecked after graph traversal");
        backend.Services["RpcSs"].BeforeObserve=null;backend.Services["RpcSs"].Observation=Running(1);

        service.Observation=new ServiceRuntimeObservation{State=ServiceRuntimeState.Paused};
        Reject(()=>Apply(backend,store,service.Observation,ServiceRuntimeState.Running),"paused state refused");
        service.Observation=Running(4);service.Observation.CanStop=false;
        Reject(()=>Apply(backend,store,service.Observation,ServiceRuntimeState.Stopped),"non-stoppable running service refused");
        service.Observation=Running(4);service.Observation.ProcessCreationFileTime=0;
        Reject(()=>Apply(backend,store,service.Observation,ServiceRuntimeState.Stopped),"missing process creation identity refused");
        service.Observation=Running(5);
        Reject(()=>Apply(backend,store,running,ServiceRuntimeState.Stopped),"stale running process preview refused");
        service.Observation=stopped;
        var changedConfiguration=Configuration("MapsBroker",new[]{"RpcSs"});changedConfiguration.Account="LocalService";
        Reject(()=>ServiceRuntimeManager.ApplyCore(backend,store,NoStartup,changedConfiguration,stopped,ServiceRuntimeState.Running,TimeSpan.Zero),"stale SCM identity refused");
        Reject(()=>ServiceRuntimeManager.ApplyCore(backend,store,name=>true,original,stopped,ServiceRuntimeState.Running,TimeSpan.Zero),"startup backup blocks runtime changes");
        Check(store.Record==null&&service.Transitions==0,"invalid previews and interlock cause no backup or control requests");

        var startup=new StartupStore();
        Reject(()=>ServiceManager.ApplyCore(backend,startup,original,ServiceStartupMode.Automatic,name=>true),"runtime backup blocks startup-mode apply");
        startup.Record=new ServiceBackup{Version=1,Id=Guid.NewGuid().ToString("N"),Original=original,Target=ServiceStartupMode.Automatic};
        Reject(()=>ServiceManager.RestoreCore(backend,startup,startup.Record,original,ServiceRestoreIntent.FinalizeOriginal,name=>true),
            "runtime backup blocks startup-mode restoration");
        Check(service.ModeWrites==0,"startup interlock causes no configuration writes");

        store.FailSave=true;
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"failed backup blocks native control request");
        Check(service.Transitions==0&&store.Record==null,"no control request without durable backup");
        store.FailSave=false;
        store.LoseSave=true;
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"backup readback must match before native control");
        Check(service.Transitions==0&&store.Record==null,"missing readback blocks control request");
        store.LoseSave=false;
        store.AfterSave=()=>service.Observation=Running(55);
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"post-backup concurrent state change refused");
        Check(store.Record!=null&&service.Transitions==0,"post-backup conflict retains intent");
        service.Observation=stopped;
        Restore(backend,store);
        Check(store.Record==null&&service.Transitions==0,"original state finalizes unissued intent without a control request");
        store.AfterSave=()=>backend.Services["DcomLaunch"].Observation=Stopped();
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"post-backup dependency change refused");
        backend.Services["DcomLaunch"].Observation=Running(2);
        Restore(backend,store);
        store.AfterSave=null;

        store.BeforeLoad=()=>{if(store.Record!=null)backend.Services["RpcSs"].Observation=Stopped();};
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"dependency changed at startup journal readback blocks runtime control");
        Check(store.Record!=null&&service.Transitions==0,"late journal dependency conflict retains intent without control");
        store.BeforeLoad=null;backend.Services["RpcSs"].Observation=Running(1);
        Restore(backend,store);

        bool startupAppeared=false;
        store.AfterSave=()=>startupAppeared=true;
        Reject(()=>ServiceRuntimeManager.ApplyCore(backend,store,name=>startupAppeared,original,stopped,ServiceRuntimeState.Running,TimeSpan.Zero),"startup interlock rechecked after backup");
        Check(service.Transitions==0&&store.Record!=null,"late startup backup blocks native mutation");
        store.AfterSave=null;
        Restore(backend,store);

        service.BeforeTransition=()=>Check(store.Record!=null&&store.Record.Configuration.Matches(original),"durable original runtime intent precedes control request");
        Apply(backend,store,stopped,ServiceRuntimeState.Running);
        Check(Status(backend,store)=="Changed"&&store.Record.Version==2&&store.Record.Original.State==ServiceRuntimeState.Stopped&&
            store.Record.VerifiedTarget.MatchesPreview(service.Observation),"start verified and process observation recorded");
        Check(store.Record.CreatedUtcTicks.HasValue&&store.Record.CreatedUtc.HasValue&&store.Record.CreatedUtc.Value.Kind==DateTimeKind.Utc&&
            store.Record.CreatedUtc.Value.Ticks==store.Record.CreatedUtcTicks.Value,"new runtime transaction records exact UTC creation ticks");
        Reject(()=>Apply(backend,store,service.Observation,ServiceRuntimeState.Stopped),"existing runtime backup blocks another change");
        var verified=service.Observation;
        service.Observation=Running(300);
        Check(Status(backend,store)=="Conflict","replacement running process detected");
        Reject(()=>Restore(backend,store),"rollback refuses a different running process");
        service.Observation=Running(verified.ProcessId);service.Observation.ProcessCreationFileTime+=1;
        Reject(()=>Restore(backend,store),"rollback refuses recycled process ID");
        service.Observation=verified;
        int before=service.Transitions;
        startupAppeared=true;
        Reject(()=>ServiceRuntimeManager.RestoreCore(backend,store,name=>startupAppeared,store.Record,original,verified,
            ServiceRestoreIntent.ReverseVerifiedTarget,TimeSpan.Zero),"startup backup blocks runtime rollback");
        Check(service.Transitions==before,"runtime interlock preserves current running service");
        Reject(()=>ServiceRuntimeManager.RestoreCore(backend,store,NoStartup,store.Record,original,stopped,
            ServiceRestoreIntent.FinalizeOriginal,TimeSpan.Zero),"finalize-only runtime approval cannot turn into a stop request");
        Check(service.Transitions==before&&store.Record!=null,"changed finalize-only runtime preview preserves running service");
        store.LoseRestoreIntent=true;
        Reject(()=>Restore(backend,store),"runtime inverse intent readback required before control");
        Check(service.Transitions==before&&!store.Record.RestorePending,"missing runtime inverse marker causes no process control");
        store.LoseRestoreIntent=false;
        Restore(backend,store);
        Check(service.Observation.State==ServiceRuntimeState.Stopped&&store.Record==null,"start rolled back to stopped");

        service.Observation=running;
        Apply(backend,store,running,ServiceRuntimeState.Stopped);
        Check(Status(backend,store)=="Changed"&&service.Observation.State==ServiceRuntimeState.Stopped,"stop verified and original running state saved");
        backend.Services["RpcSs"].Observation=Stopped();
        Reject(()=>Restore(backend,store),"rollback never starts stopped prerequisites");
        Check(store.Record!=null&&service.Observation.State==ServiceRuntimeState.Stopped,"blocked restart retains recovery intent");
        backend.Services["RpcSs"].Observation=Running(1);
        int journalReads=0;
        store.BeforeLoad=()=>{if(++journalReads==2)backend.Services["RpcSs"].Observation=Stopped();};
        before=service.Transitions;
        Reject(()=>Restore(backend,store),"dependency changed at rollback journal readback blocks restart");
        Check(service.Transitions==before&&store.Record!=null,"rollback journal race retains stopped service and backup");
        store.BeforeLoad=null;backend.Services["RpcSs"].Observation=Running(1);
        Restore(backend,store);
        Check(store.Record==null&&service.Observation.State==ServiceRuntimeState.Running,"stopped service restarted for rollback");

        Apply(backend,store,service.Observation,ServiceRuntimeState.Stopped);
        var approvedStopped=service.Observation;
        service.Observation=Running(700);
        before=service.Transitions;
        ServiceRuntimeManager.RestoreCore(backend,store,NoStartup,store.Record,original,approvedStopped,
            ServiceRestoreIntent.ReverseVerifiedTarget,TimeSpan.Zero);
        Check(service.Transitions==before&&store.Record==null,"natural return to original running state finalizes without touching new process");

        service.Observation=stopped;
        service.FailBeforeTransition=true;
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"control request interruption before mutation");
        service.FailBeforeTransition=false;
        before=service.Transitions;
        Restore(backend,store);
        Check(store.Record==null&&service.Transitions==before,"pre-control interruption reconciled without mutation");
        service.FailAfterTransition=true;
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"control request interruption after mutation");
        service.FailAfterTransition=false;
        Check(store.Record!=null&&store.Record.VerifiedTarget==null&&Status(backend,store)=="Unverified","interrupted start retains unverified target intent");
        before=service.Transitions;
        Reject(()=>Restore(backend,store),"unverified running target cannot receive a stop");
        Check(service.Transitions==before&&store.Record!=null,"unverified running target left untouched");
        service.Observation=stopped;
        Restore(backend,store);
        Check(store.Record==null&&service.Transitions==before,"interrupted start finalizes after original state returns");

        service.Observation=Running(600);
        service.FailAfterTransition=true;
        Reject(()=>Apply(backend,store,service.Observation,ServiceRuntimeState.Stopped),"interrupted stop leaves uncertain target");
        service.FailAfterTransition=false;
        Check(Status(backend,store)=="Unverified","unverified stopped target detected");
        before=service.Transitions;
        Reject(()=>Restore(backend,store),"unverified stopped target cannot receive a start");
        service.Observation=Running(601);
        Restore(backend,store);
        Check(store.Record==null&&service.Transitions==before,"interrupted stop finalizes after original running state returns");
        service.Observation=stopped;

        service.TransitionResult=new ServiceRuntimeObservation{State=ServiceRuntimeState.StartPending};
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"bounded wait refuses unresolved StartPending");
        Check(store.Record!=null&&Status(backend,store)=="Pending","timeout retains pending backup");
        Reject(()=>Restore(backend,store),"rollback refuses a pending service transition");
        service.TransitionResult=null;
        service.Observation=Running(888);
        Reject(()=>Restore(backend,store),"settled timeout remains unverified");
        service.Observation=stopped;
        before=service.Transitions;
        Restore(backend,store);
        Check(store.Record==null&&service.Transitions==before,"settled timeout finalizes once original returns");

        service.TransitionResult=new ServiceRuntimeObservation{State=ServiceRuntimeState.Stopped,Win32ExitCode=1067};
        Reject(()=>Apply(backend,store,stopped,ServiceRuntimeState.Running),"unexpected process exit reported and backup retained");
        service.TransitionResult=null;
        before=service.Transitions;
        Restore(backend,store);
        Check(store.Record==null&&service.Transitions==before,"naturally stopped failed start finalized without another control");

        store.FailVerify=true;
        Reject(()=>Apply(backend,store,service.Observation,ServiceRuntimeState.Running),"target journal verification failure retained");
        Check(store.Record!=null&&store.Record.VerifiedTarget==null&&Status(backend,store)=="Unverified","durable original survives target update failure");
        store.FailVerify=false;
        Reject(()=>Restore(backend,store),"failed target update blocks reverse control");
        service.Observation=stopped;
        Restore(backend,store);
        store.LoseVerify=true;
        Reject(()=>Apply(backend,store,service.Observation,ServiceRuntimeState.Running),"verified target must survive journal readback");
        Check(store.Record!=null&&store.Record.VerifiedTarget==null&&Status(backend,store)=="Unverified","lost target observation leaves original backup");
        store.LoseVerify=false;
        Reject(()=>Restore(backend,store),"lost target readback blocks reverse control");
        service.Observation=stopped;
        Restore(backend,store);
        Apply(backend,store,stopped,ServiceRuntimeState.Running);
        store.FailRemove=true;
        Reject(()=>Restore(backend,store),"rollback finalization failure retained");
        Check(store.Record!=null&&service.Observation.State==ServiceRuntimeState.Stopped,"original verified despite journal removal failure");
        before=service.Transitions;store.FailRemove=false;
        Restore(backend,store);
        Check(store.Record==null&&service.Transitions==before,"rollback finalization can retry without a second process control");

        service.AfterTransition=()=>service.Configuration=changedConfiguration;
        Reject(()=>Apply(backend,store,service.Observation,ServiceRuntimeState.Running),"post-control SCM identity conflict retained");
        Check(store.Record!=null&&Status(backend,store)=="Conflict","identity conflict prevents automatic recovery");
        Reject(()=>Restore(backend,store),"rollback refuses changed SCM identity");
        service.Configuration=original;service.AfterTransition=null;
        Reject(()=>Restore(backend,store),"restored configuration alone does not verify uncertain target");
        service.Observation=stopped;
        Restore(backend,store);

        // Cancel before a journal, after its durable save, and after an
        // accepted SCM request. The fake backend never runs a real service.
        before=service.Transitions;
        Cancelled(()=>ServiceRuntimeManager.ApplyCore(backend,store,NoStartup,original,stopped,
            ServiceRuntimeState.Running,TimeSpan.Zero,new CancellationToken(true)),"pre-cancelled runtime apply");
        Check(store.Record==null&&service.Transitions==before,"pre-cancellation creates no runtime journal or control");
        using(var cancellation=new CancellationTokenSource()){
            backend.Services["RpcSs"].BeforeObserve=()=>cancellation.Cancel();
            Cancelled(()=>ServiceRuntimeManager.ApplyCore(backend,store,NoStartup,original,stopped,
                ServiceRuntimeState.Running,TimeSpan.Zero,cancellation.Token),"cancel during dependency preflight");
            backend.Services["RpcSs"].BeforeObserve=null;
            Check(store.Record==null&&service.Transitions==before,"preflight cancellation creates no runtime journal or control");
        }
        using(var cancellation=new CancellationTokenSource()){
            store.AfterSave=()=>cancellation.Cancel();
            Cancelled(()=>ServiceRuntimeManager.ApplyCore(backend,store,NoStartup,original,stopped,
                ServiceRuntimeState.Running,TimeSpan.Zero,cancellation.Token),"cancel after durable forward intent");
            store.AfterSave=null;
            Check(store.Record!=null&&Status(backend,store)=="Original"&&service.Transitions==before,
                "cancellation after forward intent precedes native control");
            using(var finalizeCancellation=new CancellationTokenSource()){
                int finalizeReads=0;
                store.BeforeLoad=()=>{if(++finalizeReads==2)finalizeCancellation.Cancel();};
                Cancelled(()=>ServiceRuntimeManager.RestoreCore(backend,store,NoStartup,store.Record,original,stopped,
                    ServiceRestoreIntent.FinalizeOriginal,TimeSpan.Zero,finalizeCancellation.Token),
                    "cancel during original-state finalization checks");
                Check(store.Record!=null&&service.Transitions==before,"canceled finalization preserves backup without service control");
                store.BeforeLoad=null;
            }
            Restore(backend,store);
        }
        using(var cancellation=new CancellationTokenSource()){
            service.AfterTransition=()=>cancellation.Cancel();
            Cancelled(()=>ServiceRuntimeManager.ApplyCore(backend,store,NoStartup,original,stopped,
                ServiceRuntimeState.Running,TimeSpan.Zero,cancellation.Token),"cancel after accepted start request");
            service.AfterTransition=null;
            Check(store.Record!=null&&store.Record.VerifiedTarget==null&&Status(backend,store)=="Unverified"&&service.Transitions==before+1,
                "accepted canceled runtime start retains unverified original intent");
            Reject(()=>Restore(backend,store),"canceled accepted start cannot cause an unverified reverse");
            service.Observation=stopped;Restore(backend,store);
        }
        using(var cancellation=new CancellationTokenSource()){
            service.TransitionResult=new ServiceRuntimeObservation{State=ServiceRuntimeState.StartPending};
            service.BeforeObserve=()=>{if(service.Observation.State==ServiceRuntimeState.StartPending)cancellation.Cancel();};
            Cancelled(()=>ServiceRuntimeManager.ApplyCore(backend,store,NoStartup,original,stopped,
                ServiceRuntimeState.Running,TimeSpan.FromSeconds(2),cancellation.Token),"cancel during pending start wait");
            service.BeforeObserve=null;service.TransitionResult=null;
            Check(Status(backend,store)=="Pending","canceled pending state remains journaled");
            service.Observation=Running(760);
            Check(Status(backend,store)=="Unverified","settled canceled start remains unverified");
            Reject(()=>Restore(backend,store),"settled canceled start cannot receive another control");
            service.Observation=stopped;Restore(backend,store);
        }

        Apply(backend,store,stopped,ServiceRuntimeState.Running);
        var approvedRunning=service.Observation;before=service.Transitions;
        Cancelled(()=>ServiceRuntimeManager.RestoreCore(backend,store,NoStartup,store.Record,original,approvedRunning,
            ServiceRestoreIntent.ReverseVerifiedTarget,TimeSpan.Zero,new CancellationToken(true)),"cancel before reverse intent");
        Check(!store.Record.RestorePending&&service.Transitions==before,"pre-canceled reverse preserves verified forward intent");
        using(var cancellation=new CancellationTokenSource()){
            store.AfterBeginRestore=()=>cancellation.Cancel();
            Cancelled(()=>ServiceRuntimeManager.RestoreCore(backend,store,NoStartup,store.Record,original,approvedRunning,
                ServiceRestoreIntent.ReverseVerifiedTarget,TimeSpan.Zero,cancellation.Token),"cancel after durable reverse intent before control");
            store.AfterBeginRestore=null;
            Check(store.Record.RestorePending&&Status(backend,store)=="Unverified"&&service.Transitions==before,
                "reverse cancellation after journal intent leaves current target untouched");
            Reject(()=>Restore(backend,store),"pending inverse journal blocks repeated reverse");
            service.Observation=stopped;Restore(backend,store);
        }
        Apply(backend,store,stopped,ServiceRuntimeState.Running);
        approvedRunning=service.Observation;before=service.Transitions;
        using(var cancellation=new CancellationTokenSource()){
            service.TransitionResult=new ServiceRuntimeObservation{State=ServiceRuntimeState.StopPending};
            service.AfterTransition=()=>cancellation.Cancel();
            Cancelled(()=>ServiceRuntimeManager.RestoreCore(backend,store,NoStartup,store.Record,original,approvedRunning,
                ServiceRestoreIntent.ReverseVerifiedTarget,TimeSpan.Zero,cancellation.Token),"cancel after accepted reverse control");
            service.AfterTransition=null;service.TransitionResult=null;
            Check(store.Record.RestorePending&&Status(backend,store)=="Pending"&&service.Transitions==before+1,
                "canceled inverse request retains durable pending marker");
            service.Observation=approvedRunning;
            Check(Status(backend,store)=="Unverified","return to verified forward target does not clear uncertain reverse intent");
            Reject(()=>Restore(backend,store),"canceled inverse cannot issue another stop against reverted target");
            service.Observation=stopped;
            before=service.Transitions;
            Restore(backend,store);
            Check(store.Record==null&&service.Transitions==before,"observed original finalizes canceled inverse without a second control");
        }

        service.Observation=Running(950);
        Apply(backend,store,service.Observation,ServiceRuntimeState.Stopped);
        store.FailRemove=true;
        Reject(()=>Restore(backend,store),"inverse cleanup failure retains runtime reverse marker");
        Check(store.Record.RestorePending&&Status(backend,store)=="Original","inverse original can be finalized after journal failure");
        service.Observation=stopped;
        Check(Status(backend,store)=="Unverified","external stopped target after failed inverse finalization is unverified");
        before=service.Transitions;
        Reject(()=>Restore(backend,store),"external target cannot repeat inverse after finalization failure");
        Check(service.Transitions==before,"ambiguous inverse blocks additional process control");
        service.Observation=Running(951);store.FailRemove=false;Restore(backend,store);

        service.Observation=Running(960);
        store.Record=new ServiceRuntimeBackup{Version=1,Id=Guid.NewGuid().ToString("N"),Configuration=original,
            Original=stopped,Target=ServiceRuntimeState.Running,VerifiedTarget=service.Observation};
        Check(Status(backend,store)=="Changed","legacy verified runtime v1 target remains reviewable");
        store.AfterBeginRestore=()=>Check(store.Record.Version==2&&store.Record.RestorePending,"legacy runtime reverse is durably promoted to v2");
        Restore(backend,store);
        store.AfterBeginRestore=null;
        Check(store.Record==null&&service.Observation.State==ServiceRuntimeState.Stopped,"legacy verified runtime backup can be restored");

        var shared=Configuration("MapsBroker",new[]{"RpcSs"});shared.ServiceType=0x20;
        service.Configuration=shared;service.Observation=Stopped();before=service.Transitions;
        Reject(()=>Apply(backend,store,service.Observation,ServiceRuntimeState.Running),"shared process start refused");
        service.Observation=running;
        Reject(()=>Apply(backend,store,running,ServiceRuntimeState.Stopped),"shared process stop refused");
        Check(store.Record==null&&service.Transitions==before,"shared process controls refused before journal creation");
        store.Record=new ServiceRuntimeBackup{Version=1,Id=Guid.NewGuid().ToString("N"),Configuration=shared,
            Original=Stopped(),Target=ServiceRuntimeState.Running,VerifiedTarget=running};
        ServiceRuntimeManager.ValidateBackup(store.Record,shared.Name);
        Check(Status(backend,store)=="Unavailable","legacy shared-host target cannot verify service generation");
        Reject(()=>Restore(backend,store),"legacy shared-host target inverse refused");
        Check(store.Record!=null&&service.Transitions==before,"legacy shared journal retained without control");
        service.Observation=Stopped();Restore(backend,store);
        Check(store.Record==null&&service.Transitions==before,"explicit exact-original shared journal finalization requires no SCM control");
        service.Configuration=original;
        TimestampFixtures(backend,store,original);

        // Native read-only SCM probe. No runtime control rights are requested.
        using(var native=new NativeServiceBackend().OpenRuntime("EventLog",false)){
            var observed=native.Observe();
            Check(native.Read().Name=="EventLog"&&ServiceRuntimeManager.Stable(observed.State),"native SCM runtime status query");
        }
        using(var cancellation=new CancellationTokenSource()){
            cancellation.Cancel();
            try{ServiceManager.List(cancellation.Token);}
            catch(OperationCanceledException){Check(true,"pre-canceled inventory exits before reading");return;}
        }
        throw new InvalidOperationException("Canceled service inventory unexpectedly completed.");
    }

    private static void TimestampFixtures(Backend backend,Store store,ServiceSnapshot original)
    {
        var json=new JavaScriptSerializer();
        long exact=new DateTime(2026,2,3,14,25,40,DateTimeKind.Utc).Ticks+7654321;
        var stopped=Stopped();
        var running=Running(980);
        var record=new ServiceRuntimeBackup{Version=2,Id=Guid.NewGuid().ToString("N"),CreatedUtcTicks=exact,
            Configuration=original,Original=stopped,Target=ServiceRuntimeState.Running};
        string encoded=json.Serialize(record);
        var decoded=json.Deserialize<ServiceRuntimeBackup>(encoded);
        Check(encoded.Contains("\"CreatedUtcTicks\":"+exact.ToString(CultureInfo.InvariantCulture))&&
            !encoded.Contains("\"CreatedUtc\":")&&record.Matches(decoded)&&decoded.CreatedUtc.Value.Ticks==exact&&
            decoded.CreatedUtc.Value.Kind==DateTimeKind.Utc,"runtime creation ticks survive exact numeric JSON serialization");
        Check(record.Matches(ServiceRuntimeManager.RegistryRuntimeBackups.Decode(encoded,original.Name)),"canonical runtime journal roundtrip");
        var old1=json.Serialize(new {Version=1,record.Id,record.Configuration,record.Original,record.Target,VerifiedTarget=running});
        var old2=json.Serialize(new {Version=2,record.Id,record.Configuration,record.Original,record.Target,VerifiedTarget=running,RestorePending=false});
        Check(ServiceRuntimeManager.RegistryRuntimeBackups.Decode(old1,original.Name).Version==1&&
            ServiceRuntimeManager.RegistryRuntimeBackups.Decode(old2,original.Name).VerifiedTarget!=null,"actual historical runtime writer shapes accepted");
        Reject(()=>ServiceRuntimeManager.RegistryRuntimeBackups.Decode(encoded.Replace("\"RestorePending\":false","\"RestorePending\":true,\"RestorePending\":false"),original.Name),
            "duplicate runtime reverse flag rejected");
        Reject(()=>ServiceRuntimeManager.RegistryRuntimeBackups.Decode(encoded.Replace("\"ServiceType\":16","\"ServiceType\":\"16\""),original.Name),
            "nested runtime scalar coercion rejected");
        Reject(()=>ServiceRuntimeManager.RegistryRuntimeBackups.Decode(encoded.Replace("\"CanStop\":false","\"CanStop\":false,\"CanStop\":false"),original.Name),
            "duplicate runtime observation field rejected");
        Reject(()=>ServiceRuntimeManager.RegistryRuntimeBackups.Decode(encoded.Insert(encoded.Length-1,",\"extra\":0"),original.Name),"unknown runtime field rejected");
        var verified=decoded.WithVerifiedTarget(running);
        var pending=verified.WithRestorePending();
        Check(verified.CreatedUtcTicks==exact&&pending.CreatedUtcTicks==exact&&
            pending.Matches(json.Deserialize<ServiceRuntimeBackup>(json.Serialize(pending))),
            "runtime verified observation and reverse marker preserve creation ticks exactly");
        var changed=json.Deserialize<ServiceRuntimeBackup>(json.Serialize(verified));
        changed.CreatedUtcTicks=exact+1;
        Check(!verified.Matches(changed),"runtime journal identity detects a one-tick metadata change");

        foreach(int version in new[]{1,2}){
            var legacy=json.Deserialize<ServiceRuntimeBackup>(json.Serialize(new{
                Version=version,Id=Guid.NewGuid().ToString("N"),Configuration=original,Original=stopped,
                Target=ServiceRuntimeState.Running,VerifiedTarget=running
            }));
            Check(!legacy.CreatedUtcTicks.HasValue&&!legacy.CreatedUtc.HasValue,
                "serialized legacy runtime record retains unavailable creation time");
            store.Record=legacy;backend.Target.Observation=running;
            store.AfterBeginRestore=()=>Check(store.Record.Version==2&&store.Record.RestorePending&&
                !store.Record.CreatedUtcTicks.HasValue&&!store.Record.CreatedUtc.HasValue,
                "legacy runtime reverse marker preserves unknown creation time");
            Restore(backend,store);store.AfterBeginRestore=null;
            Check(store.Record==null&&backend.Target.Observation.State==ServiceRuntimeState.Stopped,
                "legacy verified runtime record remains restorable");
        }
        foreach(long invalid in new[]{-1L,DateTime.MaxValue.Ticks+1}){
            var malformed=json.Deserialize<ServiceRuntimeBackup>(json.Serialize(verified));
            malformed.CreatedUtcTicks=invalid;store.Record=malformed;backend.Target.Observation=stopped;
            int previous=backend.Target.Transitions;
            Reject(()=>Restore(backend,store),"out-of-range runtime creation ticks rejected");
            Check(!malformed.CreatedUtc.HasValue&&store.Record==malformed&&backend.Target.Transitions==previous,
                "invalid runtime timestamp is unavailable and blocks journal mutation");
        }
        store.Record=verified;backend.Target.Observation=running;
        int before=backend.Target.Transitions;
        Reject(()=>ServiceRuntimeManager.RestoreCore(backend,store,NoStartup,changed,original,running,
            ServiceRestoreIntent.ReverseVerifiedTarget,TimeSpan.Zero),"changed runtime timestamp in preview blocks inverse control");
        Check(backend.Target.Transitions==before&&store.Record==verified,"timestamp mismatch leaves runtime control and journal untouched");
        backend.Target.Observation=stopped;Restore(backend,store);
        Check(ServiceManager.CreationUtc(DateTime.MinValue.Ticks).Value.Ticks==DateTime.MinValue.Ticks&&
            ServiceManager.CreationUtc(DateTime.MaxValue.Ticks).Value.Ticks==DateTime.MaxValue.Ticks&&
            !ServiceManager.CreationUtc(null).HasValue,"timestamp accessor accepts exact DateTime range and preserves missing values");
    }
}
