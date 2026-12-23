using System;
using System.IO;
using Wsm;

internal static class ServiceManagerTests
{
    private sealed class Store : IServiceBackupStore
    {
        internal ServiceBackup Record;
        internal bool FailSave, FailRemove;
        internal Action AfterSave;
        public ServiceBackup Load(string name){return Record;}
        public void Save(ServiceBackup backup){
            if(FailSave)throw new IOException("Backup failure fixture.");
            Record=backup;
            if(AfterSave!=null)AfterSave();
        }
        public void Remove(ServiceBackup backup){
            if(FailRemove)throw new IOException("Finalization failure fixture.");
            Record=null;
        }
    }
    private sealed class Backend : IServiceBackend,IServiceConfiguration
    {
        internal ServiceSnapshot Current=Fixture();
        internal string[] DependentNames=new string[0];
        internal int Writes;
        internal bool FailBeforeWrite, FailAfterWrite;
        internal Action BeforeWrite;
        public IServiceConfiguration Open(string name,bool writable){return this;}
        public ServiceSnapshot Read(){return Current;}
        public string Description(){return "Service fixture";}
        public string[] Dependents(){return DependentNames;}
        public void SetMode(ServiceStartupMode mode){
            if(BeforeWrite!=null)BeforeWrite();
            if(FailBeforeWrite)throw new IOException("Before-write fixture.");
            Writes++;
            Current=Current.WithMode(mode);
            if(FailAfterWrite)throw new IOException("After-write fixture.");
        }
        public void Dispose(){}
    }

    private static ServiceSnapshot Fixture()
    {
        return new ServiceSnapshot{
            Name="MapsBroker",DisplayName="Fixture",BinaryPath=@"C:\Windows\fixture.exe",Account="LocalSystem",
            LoadGroup="",Dependencies=new[]{"RpcSs"},ServiceType=0x20,ErrorControl=1,
            Mode=ServiceStartupMode.Automatic,Delayed=true
        };
    }
    private static void Check(bool result,string name)
    {
        if(!result)throw new InvalidOperationException(name);
        Console.WriteLine("PASS service manager: "+name);
    }
    private static void Reject(Action action,string name)
    {
        try{action();}
        catch(InvalidOperationException){Console.WriteLine("PASS service manager: "+name);return;}
        catch(IOException){Console.WriteLine("PASS service manager: "+name);return;}
        throw new InvalidOperationException("Accepted: "+name);
    }
    internal static void Run()
    {
        var backend=new Backend();
        var store=new Store();
        var original=backend.Current;
        var invalid=Fixture();invalid.Name="WinDefend";
        Reject(()=>ServiceManager.ApplyCore(backend,store,invalid,ServiceStartupMode.Disabled),"non-allowlisted service refused");
        invalid=Fixture();invalid.ServiceType=1;
        Reject(()=>ServiceManager.ApplyCore(backend,store,invalid,ServiceStartupMode.Disabled),"driver service refused");
        invalid=Fixture();invalid.Name="MapsBroker_1234";
        Reject(()=>ServiceManager.ApplyCore(backend,store,invalid,ServiceStartupMode.Disabled),"per-user service name refused");
        invalid=Fixture();invalid.BinaryPath=@"C:\other.exe";
        Reject(()=>ServiceManager.ApplyCore(backend,store,invalid,ServiceStartupMode.Manual),"stale service identity refused");
        invalid=Fixture();invalid.Delayed=false;
        Reject(()=>ServiceManager.ApplyCore(backend,store,invalid,ServiceStartupMode.Manual),"stale delayed-auto flag refused");
        backend.DependentNames=new[]{"FixtureDependent"};
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Disabled),"disable with dependent refused");
        backend.Current=original.WithMode(ServiceStartupMode.Disabled);
        Reject(()=>ServiceManager.ApplyCore(backend,store,backend.Current,ServiceStartupMode.Manual),"enable without safe rollback refused");
        backend.Current=original;
        Check(backend.Writes==0&&store.Record==null,"rejected changes leave no backup or write");
        backend.DependentNames=new string[0];
        store.FailSave=true;
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Manual),"backup failure blocks SCM write");
        Check(backend.Writes==0,"no write after backup failure");
        store.FailSave=false;

        store.AfterSave=()=>backend.Current=original.WithMode(ServiceStartupMode.Disabled);
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Manual),"post-backup conflict prevents write");
        Check(store.Record!=null&&backend.Writes==0,"backup retained after mid-operation conflict");
        Reject(()=>ServiceManager.RestoreCore(backend,store,store.Record),"rollback refuses third-party mode");
        backend.Current=original;
        ServiceManager.RestoreCore(backend,store,store.Record);
        Check(store.Record==null&&backend.Writes==0,"pre-write crash reconciles without write");
        store.AfterSave=null;

        backend.BeforeWrite=()=>Check(store.Record!=null&&store.Record.Original.Matches(original),"backup exists before write");
        ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Manual);
        Check(backend.Current.Mode==ServiceStartupMode.Manual&&backend.Current.Delayed&&store.Record.Original.Matches(original),"exact startup configuration saved");
        Reject(()=>ServiceManager.ApplyCore(backend,store,backend.Current,ServiceStartupMode.Disabled),"existing backup cannot be overwritten");
        var replacement=Fixture();replacement.Mode=ServiceStartupMode.Manual;replacement.Account="LocalService";
        backend.Current=replacement;
        Reject(()=>ServiceManager.RestoreCore(backend,store,store.Record),"rollback rejects changed service identity");
        backend.Current=original.WithMode(ServiceStartupMode.Manual);
        ServiceManager.RestoreCore(backend,store,store.Record);
        Check(backend.Current.Matches(original)&&store.Record==null,"rollback restores delayed automatic mode");

        backend.FailBeforeWrite=true;
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Disabled),"interrupted write retains intent");
        Check(store.Record!=null&&backend.Current.Matches(original),"interruption before SCM update is recoverable");
        backend.FailBeforeWrite=false;
        ServiceManager.RestoreCore(backend,store,store.Record);
        backend.FailAfterWrite=true;
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Disabled),"interruption after SCM update");
        Check(store.Record!=null&&backend.Current.Mode==ServiceStartupMode.Disabled,"applied interruption retains backup");
        backend.FailAfterWrite=false;
        store.FailRemove=true;
        Reject(()=>ServiceManager.RestoreCore(backend,store,store.Record),"interrupted rollback finalization");
        Check(store.Record!=null&&backend.Current.Matches(original),"original retained after finalization failure");
        int previous=backend.Writes;
        store.FailRemove=false;
        ServiceManager.RestoreCore(backend,store,store.Record);
        Check(store.Record==null&&backend.Writes==previous,"rollback finalization retries without duplicate write");

        // Read-only native SCM integration on every Windows test host.
        // No service is created, changed, started or stopped for this probe.
        using(var service=new NativeServiceBackend().Open("EventLog",false)){
            var actual=service.Read();
            Check(actual.Name=="EventLog"&&!String.IsNullOrEmpty(actual.BinaryPath)&&actual.Dependencies!=null,
                "native SCM configuration query");
            Check(service.Dependents()!=null,"native SCM dependent enumeration");
        }
    }
}
