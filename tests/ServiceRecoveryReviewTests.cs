using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Wsm;

internal static class ServiceRecoveryReviewTests
{
    private sealed class StartupStore : IServiceBackupStore
    {
        internal ServiceBackup Record;
        internal Func<int,ServiceBackup> OnLoad;
        internal int Loads;
        public ServiceBackup Load(string name){Loads++;return OnLoad==null?Record:OnLoad(Loads);}
        public void Save(ServiceBackup backup){throw new Exception("Unexpected save");}
        public void VerifyTarget(ServiceBackup backup){throw new Exception("Unexpected verify");}
        public void BeginRestore(ServiceBackup backup){throw new Exception("Unexpected reverse intent");}
        public void Remove(ServiceBackup backup){throw new Exception("Unexpected remove");}
    }
    private sealed class RuntimeStore : IServiceRuntimeStore
    {
        internal ServiceRuntimeBackup Record;
        internal Func<int,ServiceRuntimeBackup> OnLoad;
        internal int Loads;
        public ServiceRuntimeBackup Load(string name){Loads++;return OnLoad==null?Record:OnLoad(Loads);}
        public void Save(ServiceRuntimeBackup backup){throw new Exception("Unexpected save");}
        public void VerifyTarget(ServiceRuntimeBackup backup,ServiceRuntimeObservation observation){throw new Exception("Unexpected verify");}
        public void BeginRestore(ServiceRuntimeBackup backup){throw new Exception("Unexpected reverse intent");}
        public void Remove(ServiceRuntimeBackup backup){throw new Exception("Unexpected remove");}
    }
    private sealed class Service : IServiceConfiguration,IServiceRuntimeSession
    {
        internal ServiceSnapshot Current;
        internal ServiceRuntimeObservation Observation;
        internal string[] References=new string[0];
        internal Action OnRead;
        public ServiceSnapshot Read(){if(OnRead!=null)OnRead();return Current;}
        public string Description(){return "";}
        public string[] Dependents(){return References;}
        public ServiceRuntimeObservation Observe(){return Observation;}
        public void SetMode(ServiceStartupMode mode){throw new Exception("Unexpected configuration write");}
        public void Transition(ServiceRuntimeState state){throw new Exception("Unexpected service control");}
        public void Dispose(){}
    }
    private sealed class Backend : IServiceBackend,IServiceRuntimeBackend
    {
        internal readonly Dictionary<string,Service> Entries=new Dictionary<string,Service>(StringComparer.OrdinalIgnoreCase);
        internal int Opens,WritableOpens;
        internal Service Target{get{return Entries["MapsBroker"];}}
        public Backend(){
            Entries.Add("MapsBroker",new Service{Current=Config("MapsBroker",new[]{"RpcSs"}),Observation=Stopped()});
            Entries.Add("RpcSs",new Service{Current=Config("RpcSs",new string[0]),Observation=Running(1)});
        }
        private Service Get(string name,bool writable){
            Opens++;if(writable){WritableOpens++;throw new Exception("Unexpected writable open");}return Entries[name];
        }
        public IServiceConfiguration Open(string name,bool writable){return Get(name,writable);}
        public IServiceRuntimeSession OpenRuntime(string name,bool writable){return Get(name,writable);}
    }
    private static ServiceSnapshot Config(string name,string[] dependencies)
    {
        return new ServiceSnapshot{Name=name,DisplayName="Fixture",Account="FixtureAccountSecret",BinaryPath=@"C:\FixturePrivate\service.exe",
            Dependencies=dependencies,LoadGroup="",ServiceType=0x10,ErrorControl=1,Mode=ServiceStartupMode.Manual};
    }
    private static ServiceRuntimeObservation Stopped(){return new ServiceRuntimeObservation{State=ServiceRuntimeState.Stopped};}
    private static ServiceRuntimeObservation Running(uint pid){return new ServiceRuntimeObservation{State=ServiceRuntimeState.Running,CanStop=true,
        ProcessId=pid,ProcessCreationFileTime=1000+pid};}
    private static ServiceBackup Startup(ServiceSnapshot original,ServiceStartupMode target)
    {
        return new ServiceBackup{Version=2,Id=Guid.NewGuid().ToString("N"),CreatedUtcTicks=42,Original=original,Target=target,VerifiedTarget=true};
    }
    private static ServiceRuntimeBackup Runtime(ServiceSnapshot configuration)
    {
        return new ServiceRuntimeBackup{Version=2,Id=Guid.NewGuid().ToString("N"),CreatedUtcTicks=43,
            Configuration=configuration,Original=Stopped(),Target=ServiceRuntimeState.Running,VerifiedTarget=Running(4)};
    }
    private static void Check(bool result,string message)
    {
        if(!result)throw new InvalidOperationException(message);
        Console.WriteLine("PASS service recovery review: "+message);
    }
    private static ServiceRecoveryReviewResult Review(Backend backend,StartupStore startup,RuntimeStore runtime)
    {
        var result=ServiceRecoveryReview.ReadCore("MapsBroker",backend,backend,startup,runtime,false,CancellationToken.None);
        if(backend.WritableOpens!=0)throw new InvalidOperationException("Writable fixture opened.");
        return result;
    }
    internal static void Run()
    {
        var backend=new Backend();var startup=new StartupStore();var runtime=new RuntimeStore();
        var config=backend.Target.Current;
        var result=Review(backend,startup,runtime);
        Check(result.Startup.Status==ServiceRecoveryReviewStatus.NoRecord&&result.Runtime.Status==ServiceRecoveryReviewStatus.NoRecord&&
            startup.Loads==2&&runtime.Loads==2&&backend.Opens==0,"empty journals confirmed twice without SCM opens");

        startup.Record=Startup(config,ServiceStartupMode.Disabled);
        backend.Target.Current=config.WithMode(ServiceStartupMode.Disabled);
        result=Review(backend,startup,runtime);
        Check(result.Startup.Status==ServiceRecoveryReviewStatus.ReverseReviewable&&result.Startup.RecordPresent&&
            result.Startup.CreatedUtc.Value.Ticks==42&&result.Startup.ConfigurationDifferences.Length==0,"verified startup target and exact metadata");
        startup.Record=startup.Record.WithRestorePending();
        Check(Review(backend,startup,runtime).Startup.Status==ServiceRecoveryReviewStatus.Unverified,"pending inverse blocks startup review");
        startup.Record=Startup(config,ServiceStartupMode.Disabled);startup.Record.Version=1;startup.Record.VerifiedTarget=false;startup.Record.CreatedUtcTicks=null;
        Check(Review(backend,startup,runtime).Startup.Status==ServiceRecoveryReviewStatus.Unverified,"legacy target remains unverified");
        backend.Target.Current=config;backend.Target.References=new[]{"Dependent"};
        Check(Review(backend,startup,runtime).Startup.Status==ServiceRecoveryReviewStatus.FinalizeReviewable,"original configuration can finalize without inverse");
        startup.Record=Startup(config.WithMode(ServiceStartupMode.Disabled),ServiceStartupMode.Manual);
        Check(Review(backend,startup,runtime).Startup.Status==ServiceRecoveryReviewStatus.Blocked,"dependent blocks reverse disable");
        backend.Target.References=new string[0];
        int targetReads=0;
        backend.Target.OnRead=delegate{if(++targetReads==3)backend.Target.Current=config.WithMode(ServiceStartupMode.Automatic);};
        Check(Review(backend,startup,runtime).Startup.Status==ServiceRecoveryReviewStatus.Blocked,
            "startup configuration change during dependency verification blocks reverse review");
        backend.Target.OnRead=null;
        var divergent=config.WithMode(ServiceStartupMode.Automatic);divergent.Account="AnotherSecret";
        backend.Target.Current=divergent;
        result=Review(backend,startup,runtime);
        var report=ServiceRecoveryReview.Report(result,true);
        Check(result.Startup.Status==ServiceRecoveryReviewStatus.Conflict&&result.Startup.ConfigurationDifferences.Contains("Account")&&
            result.Startup.ConfigurationDifferences.Contains("StartupMode")&&report.Contains("Service account")&&!report.Contains("AnotherSecret")&&
            !report.Contains("FixturePrivate")&&report.Contains("separate approval")&&report.Contains("elevated administrator"),"conflict field labels without raw configuration values");
        Check(ServiceRecoveryReview.Report(result,false).Contains("Конфликт"),"localized report");

        backend.Target.Current=config;startup.Record=Startup(config,ServiceStartupMode.Disabled);
        runtime.Record=Runtime(config);backend.Target.Observation=Running(4);
        result=Review(backend,startup,runtime);
        Check(result.Startup.Status==ServiceRecoveryReviewStatus.Interlocked&&result.Runtime.Status==ServiceRecoveryReviewStatus.Interlocked&&
            result.Startup.OtherJournalPresent&&result.Runtime.OtherJournalPresent,"both journals interlock current recovery candidates");
        startup.Record.CreatedUtcTicks=-1;
        result=Review(backend,startup,runtime);
        Check(result.Startup.Status==ServiceRecoveryReviewStatus.JournalUnavailable&&result.Runtime.Status==ServiceRecoveryReviewStatus.InterlockUnavailable,
            "corrupt startup record independently blocks runtime recovery");
        startup.Record=null;
        result=Review(backend,startup,runtime);
        Check(result.Runtime.Status==ServiceRecoveryReviewStatus.ReverseReviewable&&result.Runtime.VerifiedTarget&&result.Runtime.CreatedUtc.Value.Ticks==43,
            "verified running instance and prerequisite graph reviewed");
        int dependencyReads=0;
        backend.Entries["RpcSs"].OnRead=delegate{
            if(++dependencyReads==2)backend.Target.Observation=Running(5);
        };
        Check(Review(backend,startup,runtime).Runtime.Status==ServiceRecoveryReviewStatus.Blocked,
            "runtime state change during dependency verification blocks reverse review");
        backend.Entries["RpcSs"].OnRead=null;backend.Target.Observation=Running(4);
        backend.Entries["RpcSs"].Observation=Stopped();
        Check(Review(backend,startup,runtime).Runtime.Status==ServiceRecoveryReviewStatus.Blocked,"stopped prerequisite blocks runtime reverse");
        backend.Entries["RpcSs"].Observation=Running(1);
        backend.Target.Observation=Running(5);
        result=Review(backend,startup,runtime);
        Check(result.Runtime.Status==ServiceRecoveryReviewStatus.Conflict&&result.Runtime.RunningIdentityDiffersOrUnavailable,"running process identity conflict");
        backend.Target.Observation=new ServiceRuntimeObservation{State=ServiceRuntimeState.StopPending};
        Check(Review(backend,startup,runtime).Runtime.Status==ServiceRecoveryReviewStatus.Pending,"runtime transition pending");
        backend.Target.Observation=Running(4);runtime.Record=runtime.Record.WithRestorePending();
        Check(Review(backend,startup,runtime).Runtime.Status==ServiceRecoveryReviewStatus.Unverified,"pending runtime inverse unverified");
        backend.Target.Observation=Stopped();backend.Target.References=new[]{"Dependent"};
        Check(Review(backend,startup,runtime).Runtime.Status==ServiceRecoveryReviewStatus.FinalizeReviewable,"original runtime state can finalize without inverse");

        backend.Target.References=new string[0];
        startup.Loads=runtime.Loads=0;
        startup.OnLoad=count=>count==1?null:Startup(config,ServiceStartupMode.Disabled);
        result=Review(backend,startup,runtime);
        Check(result.Startup.Status==ServiceRecoveryReviewStatus.ChangedDuringReview&&result.Runtime.Status==ServiceRecoveryReviewStatus.ChangedDuringReview&&
            result.Runtime.JournalChangedDuringReview,"new opposite journal invalidates review");
        startup.OnLoad=count=>{throw new IOException("Fixture unavailable");};
        result=Review(backend,startup,runtime);
        Check(result.Startup.Status==ServiceRecoveryReviewStatus.JournalUnavailable&&result.Runtime.Status==ServiceRecoveryReviewStatus.InterlockUnavailable,"provider failure independent");
        startup.OnLoad=null;
        runtime.Loads=0;runtime.OnLoad=count=>count==1?runtime.Record:null;
        Check(Review(backend,startup,runtime).Runtime.Status==ServiceRecoveryReviewStatus.ChangedDuringReview,"runtime record removed during review");
        runtime.OnLoad=null;
        using(var cancellation=new CancellationTokenSource()){
            startup.Loads=runtime.Loads=0;cancellation.Cancel();
            result=ServiceRecoveryReview.ReadCore("MapsBroker",backend,backend,startup,runtime,true,cancellation.Token);
            Check(result.Cancelled&&startup.Loads==0&&runtime.Loads==0,"pre-cancelled review reads no journal");
        }
        using(var cancellation=new CancellationTokenSource()){
            backend.Target.OnRead=()=>cancellation.Cancel();
            result=ServiceRecoveryReview.ReadCore("MapsBroker",backend,backend,startup,runtime,true,cancellation.Token);
            Check(result.Cancelled&&result.Runtime.Status==ServiceRecoveryReviewStatus.Cancelled,"cancellation during SCM read leaves incomplete result");
        }
        backend.Target.OnRead=null;
        var shared=config.WithMode(config.Mode);shared.ServiceType=0x20;
        backend.Target.Current=shared;backend.Target.Observation=Running(4);
        runtime.Record=Runtime(shared);
        result=Review(backend,startup,runtime);
        Check(result.Runtime.Status==ServiceRecoveryReviewStatus.Blocked&&result.Runtime.ObservedRecoveryStatus=="Unavailable"&&
            !result.Runtime.RunningIdentityDiffersOrUnavailable,"shared-host legacy journal requires manual review even with matching host identity");
        backend.Target.Observation=Stopped();
        Check(Review(backend,startup,runtime).Runtime.Status==ServiceRecoveryReviewStatus.FinalizeReviewable,
            "shared-host original state supports read-only finalization review");
        Check(backend.WritableOpens==0,"all fixture observations opened read-only");
    }
}
