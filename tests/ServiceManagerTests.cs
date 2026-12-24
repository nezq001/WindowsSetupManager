using System;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;
using Wsm;

internal static class ServiceManagerTests
{
    private sealed class Store : IServiceBackupStore
    {
        internal ServiceBackup Record;
        internal bool FailSave, FailRemove, FailVerify, LoseSave, LoseVerify, LoseRemove, LoseRestoreIntent;
        internal Action AfterSave;
        public ServiceBackup Load(string name){return Record;}
        public void Save(ServiceBackup backup){
            if(FailSave)throw new IOException("Backup failure fixture.");
            Record=LoseSave?null:backup;
            if(AfterSave!=null)AfterSave();
        }
        public void VerifyTarget(ServiceBackup backup){
            if(FailVerify)throw new IOException("Target verification fixture failed.");
            if(!backup.Matches(Record))throw new InvalidOperationException("Fixture backup changed.");
            if(!LoseVerify)Record=backup.WithVerifiedTarget();
        }
        public void BeginRestore(ServiceBackup backup){
            if(!backup.Matches(Record))throw new InvalidOperationException("Fixture backup changed.");
            if(!LoseRestoreIntent)Record=backup.WithRestorePending();
        }
        public void Remove(ServiceBackup backup){
            if(FailRemove)throw new IOException("Finalization failure fixture.");
            if(!LoseRemove)Record=null;
        }
    }
    private sealed class Backend : IServiceBackend,IServiceConfiguration
    {
        internal ServiceSnapshot Current=Fixture();
        internal string[] DependentNames=new string[0];
        internal int Writes;
        internal bool FailBeforeWrite, FailAfterWrite;
        internal Action BeforeWrite,AfterWrite,BeforeDependents;
        public IServiceConfiguration Open(string name,bool writable){return this;}
        public ServiceSnapshot Read(){return Current;}
        public string Description(){return "Service fixture";}
        public string[] Dependents(){if(BeforeDependents!=null)BeforeDependents();return DependentNames;}
        public void SetMode(ServiceStartupMode mode){
            if(BeforeWrite!=null)BeforeWrite();
            if(FailBeforeWrite)throw new IOException("Before-write fixture.");
            Writes++;
            Current=Current.WithMode(mode);
            if(AfterWrite!=null)AfterWrite();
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
        catch(InvalidDataException){Console.WriteLine("PASS service manager: "+name);return;}
        catch(IOException){Console.WriteLine("PASS service manager: "+name);return;}
        throw new InvalidOperationException("Accepted: "+name);
    }
    private static void Restore(Backend backend,Store store)
    {
        var intent=store.Record.RecoveryStatus(backend.Current)=="Original"?
            ServiceRestoreIntent.FinalizeOriginal:ServiceRestoreIntent.ReverseVerifiedTarget;
        ServiceManager.RestoreCore(backend,store,store.Record,backend.Current,intent);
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
        store.LoseSave=true;
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Manual),"missing startup journal readback blocks write");
        Check(backend.Writes==0&&store.Record==null,"no SCM write without readable durable backup");
        store.LoseSave=false;

        store.AfterSave=()=>backend.Current=original.WithMode(ServiceStartupMode.Disabled);
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Manual),"post-backup conflict prevents write");
        Check(store.Record!=null&&backend.Writes==0,"backup retained after mid-operation conflict");
        Reject(()=>Restore(backend,store),"rollback refuses third-party mode");
        backend.Current=original;
        Restore(backend,store);
        Check(store.Record==null&&backend.Writes==0,"pre-write crash reconciles without write");
        store.AfterSave=null;

        store.AfterSave=()=>backend.Current=original.WithMode(ServiceStartupMode.Manual);
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Manual),"externally applied exact target blocks startup write");
        Check(store.Record!=null&&!store.Record.VerifiedTarget&&store.Record.RecoveryStatus(backend.Current)=="Unverified"&&backend.Writes==0,
            "matching external target is not treated as an applied startup change");
        Reject(()=>Restore(backend,store),"unverified exact target cannot receive inverse startup write");
        backend.Current=original;
        Restore(backend,store);
        store.AfterSave=null;

        int dependentReads=0;
        backend.BeforeDependents=()=>{
            if(++dependentReads==2){var changed=Fixture();changed.Account="LocalService";backend.Current=changed;}
        };
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Disabled),"config changed during final dependent enumeration blocks disable");
        Check(backend.Writes==0&&store.Record!=null,"dependency-check race retains startup intent without write");
        backend.BeforeDependents=null;backend.Current=original;
        Restore(backend,store);

        backend.BeforeWrite=()=>Check(store.Record!=null&&store.Record.Original.Matches(original),"backup exists before write");
        ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Manual);
        Check(backend.Current.Mode==ServiceStartupMode.Manual&&backend.Current.Delayed&&store.Record.Original.Matches(original)&&
            store.Record.Version==2&&store.Record.VerifiedTarget&&store.Record.RecoveryStatus(backend.Current)=="Changed","exact startup configuration and verified target saved");
        Check(store.Record.CreatedUtcTicks.HasValue&&store.Record.CreatedUtc.HasValue&&store.Record.CreatedUtc.Value.Kind==DateTimeKind.Utc&&
            store.Record.CreatedUtc.Value.Ticks==store.Record.CreatedUtcTicks.Value,"new startup transaction records exact UTC creation ticks");
        Reject(()=>ServiceManager.ApplyCore(backend,store,backend.Current,ServiceStartupMode.Disabled),"existing backup cannot be overwritten");
        var replacement=Fixture();replacement.Mode=ServiceStartupMode.Manual;replacement.Account="LocalService";
        backend.Current=replacement;
        Reject(()=>Restore(backend,store),"rollback rejects changed service identity");
        backend.Current=original.WithMode(ServiceStartupMode.Manual);
        int writesBefore=backend.Writes;
        Reject(()=>ServiceManager.RestoreCore(backend,store,store.Record,original,ServiceRestoreIntent.FinalizeOriginal),
            "finalize-only startup approval cannot turn into a reverse write");
        Check(backend.Writes==writesBefore&&store.Record!=null,"changed finalize-only preview leaves target untouched");
        store.LoseRestoreIntent=true;
        Reject(()=>Restore(backend,store),"missing durable reverse startup intent blocks inverse write");
        Check(backend.Writes==writesBefore&&!store.Record.RestorePending,"failed inverse marker leaves verified forward record");
        store.LoseRestoreIntent=false;
        Restore(backend,store);
        Check(backend.Current.Matches(original)&&store.Record==null,"rollback restores delayed automatic mode");

        backend.FailBeforeWrite=true;
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Disabled),"interrupted write retains intent");
        Check(store.Record!=null&&backend.Current.Matches(original),"interruption before SCM update is recoverable");
        backend.FailBeforeWrite=false;
        Restore(backend,store);
        backend.FailAfterWrite=true;
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Disabled),"interruption after SCM update");
        Check(store.Record!=null&&backend.Current.Mode==ServiceStartupMode.Disabled&&store.Record.RecoveryStatus(backend.Current)=="Unverified",
            "applied interruption retains unverified startup target");
        backend.FailAfterWrite=false;
        Reject(()=>Restore(backend,store),"interrupted startup target cannot be reversed automatically");
        backend.Current=original;Restore(backend,store);

        store.FailVerify=true;
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Disabled),"verified target journal update failure retained");
        Check(store.Record!=null&&store.Record.RecoveryStatus(backend.Current)=="Unverified","failed target marker keeps startup intent unverified");
        Reject(()=>Restore(backend,store),"failed target marker blocks inverse write");
        store.FailVerify=false;backend.Current=original;Restore(backend,store);
        store.LoseVerify=true;
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Disabled),"verified startup target readback required");
        Check(store.Record!=null&&!store.Record.VerifiedTarget,"lost startup target readback retains backup");
        store.LoseVerify=false;backend.Current=original;Restore(backend,store);

        backend.AfterWrite=()=>{var changed=backend.Current.WithMode(backend.Current.Mode);changed.Delayed=false;backend.Current=changed;};
        Reject(()=>ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Disabled),"partial startup-mode readback with changed delayed flag");
        Check(store.Record!=null&&store.Record.RecoveryStatus(backend.Current)=="Conflict","partial readback remains conflict");
        Reject(()=>Restore(backend,store),"partial configuration readback blocks inverse write");
        backend.AfterWrite=null;backend.Current=original;Restore(backend,store);

        store.Record=new ServiceBackup{Version=1,Id=Guid.NewGuid().ToString("N"),Original=original,Target=ServiceStartupMode.Disabled};
        backend.Current=original.WithMode(ServiceStartupMode.Disabled);
        Check(store.Record.RecoveryStatus(backend.Current)=="Unverified","legacy v1 target remains readable but unverified");
        Reject(()=>Restore(backend,store),"legacy v1 target cannot be reversed without verified intent");
        backend.Current=original;Restore(backend,store);

        ServiceManager.ApplyCore(backend,store,original,ServiceStartupMode.Disabled);
        store.FailRemove=true;
        Reject(()=>Restore(backend,store),"interrupted rollback finalization");
        Check(store.Record!=null&&store.Record.RestorePending&&backend.Current.Matches(original),"original and reverse intent retained after finalization failure");
        int previous=backend.Writes;
        backend.Current=original.WithMode(ServiceStartupMode.Disabled);
        Check(store.Record.RecoveryStatus(backend.Current)=="Unverified","external target after uncertain reverse remains unverified");
        Reject(()=>Restore(backend,store),"startup inverse cannot repeat after journal-finalization failure and external target");
        Check(backend.Writes==previous,"previous inverse intent prevents another mode write");
        backend.Current=original;
        store.FailRemove=false;
        store.LoseRemove=true;
        Reject(()=>Restore(backend,store),"journal deletion readback required");
        store.LoseRemove=false;
        Restore(backend,store);
        Check(store.Record==null&&backend.Writes==previous,"rollback finalization retries without duplicate write");

        backend.BeforeWrite=null;
        var disabled=original.WithMode(ServiceStartupMode.Disabled);
        backend.Current=disabled;
        ServiceManager.ApplyCore(backend,store,disabled,ServiceStartupMode.Manual);
        int rollbackDependentReads=0;previous=backend.Writes;
        backend.BeforeDependents=()=>{
            if(++rollbackDependentReads==2){
                var changed=backend.Current.WithMode(backend.Current.Mode);changed.Account="LocalService";backend.Current=changed;
            }
        };
        Reject(()=>Restore(backend,store),"configuration change during inverse dependent check blocks startup restoration");
        Check(backend.Writes==previous&&store.Record.RestorePending&&store.Record.RecoveryStatus(backend.Current)=="Conflict",
            "durable reverse intent retained when final dependency check becomes stale");
        backend.BeforeDependents=null;backend.Current=disabled;
        Restore(backend,store);

        TimestampFixtures(backend,store,original);

        // Read-only native SCM integration on every Windows test host.
        // No service is created, changed, started or stopped for this probe.
        using(var service=new NativeServiceBackend().Open("EventLog",false)){
            var actual=service.Read();
            Check(actual.Name=="EventLog"&&!String.IsNullOrEmpty(actual.BinaryPath)&&actual.Dependencies!=null,
                "native SCM configuration query");
            Check(service.Dependents()!=null,"native SCM dependent enumeration");
        }
    }

    private static void TimestampFixtures(Backend backend,Store store,ServiceSnapshot original)
    {
        var json=new JavaScriptSerializer();
        long exact=new DateTime(2026,2,3,14,25,40,DateTimeKind.Utc).Ticks+1234567;
        var record=new ServiceBackup{Version=2,Id=Guid.NewGuid().ToString("N"),CreatedUtcTicks=exact,
            Original=original,Target=ServiceStartupMode.Manual};
        string encoded=json.Serialize(record);
        var decoded=json.Deserialize<ServiceBackup>(encoded);
        Check(encoded.Contains("\"CreatedUtcTicks\":"+exact.ToString(CultureInfo.InvariantCulture))&&
            !encoded.Contains("\"CreatedUtc\":")&&record.Matches(decoded)&&decoded.CreatedUtc.Value.Ticks==exact&&
            decoded.CreatedUtc.Value.Kind==DateTimeKind.Utc,"startup creation ticks survive exact numeric JSON serialization");
        Check(record.Matches(ServiceManager.RegistryServiceBackups.Decode(encoded,original.Name)),"canonical startup journal roundtrip");
        var old1=json.Serialize(new {Version=1,record.Id,record.Original,record.Target});
        var old2=json.Serialize(new {Version=2,record.Id,record.Original,record.Target,VerifiedTarget=true,RestorePending=false});
        Check(ServiceManager.RegistryServiceBackups.Decode(old1,original.Name).Version==1&&
            ServiceManager.RegistryServiceBackups.Decode(old2,original.Name).VerifiedTarget,"actual historical startup writer shapes accepted");
        Reject(()=>ServiceManager.RegistryServiceBackups.Decode(encoded.Replace("\"VerifiedTarget\":false","\"VerifiedTarget\":true,\"VerifiedTarget\":false"),original.Name),
            "duplicate startup verification flag rejected");
        Reject(()=>ServiceManager.RegistryServiceBackups.Decode(encoded.Replace("\"ServiceType\":32","\"ServiceType\":\"32\""),original.Name),
            "nested startup scalar coercion rejected");
        Reject(()=>ServiceManager.RegistryServiceBackups.Decode(encoded.Replace("\"Delayed\":true","\"Delayed\":true,\"Delayed\":true"),original.Name),
            "duplicate nested startup configuration field rejected");
        Reject(()=>ServiceManager.RegistryServiceBackups.Decode(encoded.Insert(encoded.Length-1,",\"extra\":0"),original.Name),"unknown startup field rejected");
        var verified=decoded.WithVerifiedTarget();
        var pending=verified.WithRestorePending();
        Check(verified.CreatedUtcTicks==exact&&pending.CreatedUtcTicks==exact&&
            pending.Matches(json.Deserialize<ServiceBackup>(json.Serialize(pending))),
            "startup verification and inverse markers preserve creation ticks exactly");
        var changed=json.Deserialize<ServiceBackup>(json.Serialize(verified));
        changed.CreatedUtcTicks=exact+1;
        Check(!verified.Matches(changed),"startup journal identity detects a one-tick metadata change");

        var legacy1=json.Deserialize<ServiceBackup>(json.Serialize(new{
            Version=1,Id=Guid.NewGuid().ToString("N"),Original=original,Target=ServiceStartupMode.Manual
        }));
        var legacy2=json.Deserialize<ServiceBackup>(json.Serialize(new{
            Version=2,Id=Guid.NewGuid().ToString("N"),Original=original,Target=ServiceStartupMode.Manual,VerifiedTarget=true
        }));
        Check(!legacy1.CreatedUtcTicks.HasValue&&!legacy1.CreatedUtc.HasValue&&!legacy2.CreatedUtcTicks.HasValue&&!legacy2.CreatedUtc.HasValue,
            "serialized legacy startup v1/v2 records retain unavailable creation time");
        backend.Current=original.WithMode(ServiceStartupMode.Manual);store.Record=legacy1;
        int previous=backend.Writes;
        Reject(()=>Restore(backend,store),"legacy startup timestamp absence does not permit unverified reverse");
        backend.Current=original;Restore(backend,store);
        Check(backend.Writes==previous&&store.Record==null,"legacy v1 startup record still finalizes original without write");
        backend.Current=original.WithMode(ServiceStartupMode.Manual);store.Record=legacy2;
        backend.BeforeWrite=()=>Check(store.Record.RestorePending&&!store.Record.CreatedUtcTicks.HasValue,
            "legacy v2 startup inverse marker preserves unknown creation time");
        Restore(backend,store);backend.BeforeWrite=null;
        Check(store.Record==null&&backend.Current.Matches(original),"legacy verified v2 startup record remains restorable");

        foreach(long invalid in new[]{-1L,DateTime.MaxValue.Ticks+1}){
            var malformed=json.Deserialize<ServiceBackup>(json.Serialize(verified));
            malformed.CreatedUtcTicks=invalid;store.Record=malformed;backend.Current=original;
            previous=backend.Writes;
            Reject(()=>Restore(backend,store),"out-of-range startup creation ticks rejected");
            Check(!malformed.CreatedUtc.HasValue&&store.Record==malformed&&backend.Writes==previous,
                "invalid startup timestamp is unavailable and blocks journal mutation");
        }
        store.Record=verified;backend.Current=original.WithMode(ServiceStartupMode.Manual);previous=backend.Writes;
        Reject(()=>ServiceManager.RestoreCore(backend,store,changed,backend.Current,ServiceRestoreIntent.ReverseVerifiedTarget),
            "changed startup timestamp in preview blocks inverse write");
        Check(backend.Writes==previous&&store.Record==verified,"timestamp mismatch leaves startup control and journal untouched");
        backend.Current=original;Restore(backend,store);
    }
}
