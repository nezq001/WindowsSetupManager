using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Wsm;

internal static class ServiceRuntimeTests
{
    private sealed class Store : IServiceRuntimeStore
    {
        internal ServiceRuntimeBackup Record;
        internal bool FailSave,LoseSave,FailVerify,LoseVerify,FailRemove;
        internal Action AfterSave;
        public ServiceRuntimeBackup Load(string name){return Record;}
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
        public void Remove(ServiceBackup backup){Record=null;}
    }
    private sealed class Service : IServiceRuntimeSession,IServiceConfiguration
    {
        internal ServiceSnapshot Configuration;
        internal ServiceRuntimeObservation Observation;
        internal string[] DependentsList=new string[0];
        internal int Transitions,ModeWrites;
        internal bool FailBeforeTransition,FailAfterTransition;
        internal Action BeforeTransition,AfterTransition;
        internal ServiceRuntimeObservation TransitionResult;
        public ServiceSnapshot Read(){return Configuration;}
        public string Description(){return "Fixture service";}
        public string[] Dependents(){return DependentsList;}
        public ServiceRuntimeObservation Observe(){return Observation;}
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
            Account="LocalSystem",LoadGroup="",Dependencies=dependencies,ServiceType=0x20,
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
        catch(IOException){Console.WriteLine("PASS service runtime: "+name);return;}
        catch(TimeoutException){Console.WriteLine("PASS service runtime: "+name);return;}
        throw new InvalidOperationException("Accepted: "+name);
    }
    private static void Apply(Backend backend,Store store,ServiceRuntimeObservation observation,ServiceRuntimeState target)
    {
        ServiceRuntimeManager.ApplyCore(backend,store,NoStartup,backend.Target.Configuration,observation,target,TimeSpan.Zero);
    }
    private static void Restore(Backend backend,Store store)
    {
        ServiceRuntimeManager.RestoreCore(backend,store,NoStartup,store.Record,TimeSpan.Zero);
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
        Reject(()=>ServiceManager.RestoreCore(backend,startup,startup.Record,name=>true),"runtime backup blocks startup-mode restoration");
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

        bool startupAppeared=false;
        store.AfterSave=()=>startupAppeared=true;
        Reject(()=>ServiceRuntimeManager.ApplyCore(backend,store,name=>startupAppeared,original,stopped,ServiceRuntimeState.Running,TimeSpan.Zero),"startup interlock rechecked after backup");
        Check(service.Transitions==0&&store.Record!=null,"late startup backup blocks native mutation");
        store.AfterSave=null;
        Restore(backend,store);

        service.BeforeTransition=()=>Check(store.Record!=null&&store.Record.Configuration.Matches(original),"durable original runtime intent precedes control request");
        Apply(backend,store,stopped,ServiceRuntimeState.Running);
        Check(Status(backend,store)=="Changed"&&store.Record.Original.State==ServiceRuntimeState.Stopped&&
            store.Record.VerifiedTarget.MatchesPreview(service.Observation),"start verified and process observation recorded");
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
        Reject(()=>ServiceRuntimeManager.RestoreCore(backend,store,name=>startupAppeared,store.Record,TimeSpan.Zero),"startup backup blocks runtime rollback");
        Check(service.Transitions==before,"runtime interlock preserves current running service");
        Restore(backend,store);
        Check(service.Observation.State==ServiceRuntimeState.Stopped&&store.Record==null,"start rolled back to stopped");

        service.Observation=running;
        Apply(backend,store,running,ServiceRuntimeState.Stopped);
        Check(Status(backend,store)=="Changed"&&service.Observation.State==ServiceRuntimeState.Stopped,"stop verified and original running state saved");
        backend.Services["RpcSs"].Observation=Stopped();
        Reject(()=>Restore(backend,store),"rollback never starts stopped prerequisites");
        Check(store.Record!=null&&service.Observation.State==ServiceRuntimeState.Stopped,"blocked restart retains recovery intent");
        backend.Services["RpcSs"].Observation=Running(1);
        Restore(backend,store);
        Check(store.Record==null&&service.Observation.State==ServiceRuntimeState.Running,"stopped service restarted for rollback");

        Apply(backend,store,service.Observation,ServiceRuntimeState.Stopped);
        service.Observation=Running(700);
        before=service.Transitions;
        Restore(backend,store);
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
}
