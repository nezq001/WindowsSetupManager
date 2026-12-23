using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Wsm;

public static class DriverJournalTests
{
    private sealed class MemoryStore : IDriverJournalStore
    {
        private readonly Dictionary<Guid,string> entries=new Dictionary<Guid,string>();
        internal int Writes;
        internal int FailWrite;
        public DriverJournalRecord[] Read()
        { return entries.Values.Select(s=>RegistryDriverJournal.Serializer().Deserialize<DriverJournalRecord>(s)).ToArray(); }
        public void Save(DriverJournalRecord row)
        {
            if (++Writes==FailWrite) throw new IOException("Disk full");
            entries[row.Id]=RegistryDriverJournal.Serializer().Serialize(row);
        }
    }
    private sealed class Lease : IDisposable {
        internal Action Release;
        public void Dispose() { Release(); }
    }
    private sealed class Fixture {
        internal readonly DriverCandidate First=new DriverCandidate {
            Instance=@"ROOT\WSM_TEST\0001", Name="Simulated device", ClassGuid="class",
            CurrentInf="oem1.inf",CurrentHash="original",CurrentSection="old",CurrentVersion="1.0",CurrentProvider="OEM",
            Inf="oem2.inf",Hash="target",Section="new",Version="2.0",Provider="OEM"
        };
        internal MemoryStore Store=new MemoryStore();
        internal DateTime Boot=new DateTime(2026,1,1,9,0,0,DateTimeKind.Utc);
        internal DateTime Now=new DateTime(2026,1,1,10,0,0,DateTimeKind.Utc);
        internal ObservedDriver Active;
        internal DriverLedger Ledger;
        private int locked;
        internal Fixture() { Original(); RestartProcess(); }
        internal void RestartProcess() {
            Ledger=new DriverLedger(Store,()=>Boot,id=>{
                if(id!=First.Instance) throw new Exception("Wrong device instance");
                if(Active==null) throw new IOException("Provider offline");
                return Active;
            },()=>Now,()=>{
                if(Interlocked.CompareExchange(ref locked,1,0)!=0) throw new InvalidOperationException("Busy");
                return new Lease {Release=()=>Interlocked.Exchange(ref locked,0)};
            });
        }
        internal void Original() {
            Active=new ObservedDriver {Present=true,Inf=First.CurrentInf,Hash=First.CurrentHash,Section=First.CurrentSection,
                Version=First.CurrentVersion,Provider=First.CurrentProvider,ClassGuid=First.ClassGuid,ProblemCode=0};
        }
        internal void Target() {
            Active=new ObservedDriver {Present=true,Inf=First.Inf,Hash=First.Hash,Section=First.Section,
                Version=First.Version,Provider=First.Provider,ClassGuid=First.ClassGuid,ProblemCode=0};
        }
        internal void RestartWindows() { Boot=Now.AddMinutes(4); Now=Now.AddMinutes(5); RestartProcess(); }
        internal DriverJournalRecord Row {get {return Ledger.Records().OrderByDescending(r=>r.Sequence).First();}}
    }
    private static int count;
    private static void Check(bool ok,string name) {
        if (!ok) throw new Exception(name);
        count++; Console.WriteLine("PASS driver journal: "+name);
    }
    private static void Reject<T>(Action action,string name) where T:Exception {
        try {action();} catch(T) {Check(true,name);return;}
        throw new Exception("Expected rejection: "+name);
    }
    public static int Run()
    {
        count=0;
        var f=new Fixture();
        Check(f.Ledger.Records().Length==0 && f.Store.Writes==0,"empty journal read-only");
        var id=f.Ledger.Install(f.First,()=>{
            Check(f.Store.Read().Single().Phase=="Installing","intent durable before install");
            f.Target();
            return true;
        });
        Check(f.Row.Status=="PendingRestart" && !f.Row.RollbackAvailable,"restart remains pending even when target active");
        f.RestartProcess(); Check(f.Row.Status=="PendingRestart","app restart is not Windows restart");
        var drifted=RegistryDriverJournal.Serializer().Deserialize<DriverCandidate>(RegistryDriverJournal.Serializer().Serialize(f.First));
        drifted.CurrentHash="third package"; f.Original(); f.Active.Hash=drifted.CurrentHash;
        Reject<InvalidOperationException>(()=>f.Ledger.Install(drifted,()=>false),"pending restart blocks another selection despite external drift");
        f.Target();
        f.RestartWindows(); Check(f.Row.Status=="InstalledAfterRestart" && f.Row.RollbackAvailable,"active target verified after boot");
        int writes=f.Store.Writes; var row=f.Row;
        Check(f.Store.Writes==writes && !RegistryDriverJournal.Serializer().Serialize(row).Contains("RollbackAvailable"),"observation never persisted");
        f.Active.ProblemCode=10; Check(f.Row.Status=="DeviceProblem" && f.Row.RollbackAvailable,"faulty target permits recovery");
        f.Active.ProblemCode=null; Check(f.Row.Status=="HealthUnknown","unknown health cannot pass verification");
        f.Active.Hash="replacement"; Check(f.Row.Status=="Drift","INF name reuse detected");
        Reject<InvalidOperationException>(()=>f.Ledger.Rollback(id,c=>{throw new Exception("Should not execute");}),"rollback refuses changed target");
        f.Active=new ObservedDriver(); Check(f.Row.Status=="Missing","missing device after reboot");
        f.Active=null; Check(f.Row.Status=="Unavailable","provider error");
        f.Target();
        f.Ledger.Rollback(id,c=>{
            Check(c.CurrentHash==f.First.CurrentHash && c.Hash==f.First.Hash,"restore receives recorded identity");
            Check(f.Store.Read().Single().Phase=="RollingBack","intent durable before rollback");
            f.Original(); return true;
        });
        Check(f.Row.Status=="PendingRestart","rollback needs separate restart");
        f.RestartWindows(); Check(f.Row.Status=="RolledBackAfterRestart","original verified after rollback restart");
        Reject<InvalidOperationException>(()=>f.Ledger.Rollback(id,c=>false),"already restored");
        var second=f.Ledger.Install(f.First,()=>{f.Target();return false;});
        Check(f.Row.Status=="Installed" && f.Row.Id==second,"no restart required");
        Reject<InvalidOperationException>(()=>f.Ledger.Rollback(id,c=>false),"superseded record blocked");

        f=new Fixture(); f.Store.FailWrite=1;
        Reject<IOException>(()=>f.Ledger.Install(f.First,()=>{throw new Exception("Unsafe callback");}),"no write intent, no mutation");
        f=new Fixture(); f.Store.FailWrite=2;
        Reject<IOException>(()=>f.Ledger.Install(f.First,()=>{f.Target();return false;}),"lost completion");
        Check(f.Row.Status=="Uncertain","interrupted install not confirmed prematurely");
        f.RestartWindows(); Check(f.Row.Status=="InstalledAfterRestart","recovery proves actual target despite lost completion");

        f=new Fixture();
        Reject<InvalidOperationException>(()=>f.Ledger.Install(f.First,()=>{throw new InvalidOperationException("API rejected");}),"native failure recorded");
        Reject<InvalidOperationException>(()=>f.Ledger.Install(f.First,()=>{throw new Exception("Unsafe retry");}),"ambiguous failure blocks replay");
        f.RestartWindows(); Check(f.Row.Status=="InstallNotApplied","interrupted original still active");
        f.Ledger.Install(f.First,()=>{
            Reject<InvalidOperationException>(()=>f.Ledger.Install(f.First,()=>false),"concurrent operation excluded");
            f.Target(); return false;
        });
        f.Active.Version="3.0";
        Check(f.Row.Status=="Drift","active package version drift");
        f=new Fixture();
        Guid backup=Guid.NewGuid();
        f.Ledger.ValidateInstall(f.First);
        Check(f.Store.Writes==0,"batch journal preflight is read-only");
        id=f.Ledger.Install(f.First,()=>{f.Target();return false;},backup);
        Check(f.Row.BackupId==backup,"verified backup identity persisted with install intent");
        f.Ledger.Rollback(id,c=>{
            var intent=f.Store.Read().Single();
            Check(intent.BeforeInf=="oem1.inf" && intent.RestoredInf=="oem91.inf" && intent.BackupId==backup &&
                c.CurrentInf=="oem91.inf" && c.CurrentHash==f.First.CurrentHash,"restaged alias durable before native rollback");
            f.Original();f.Active.Inf=c.CurrentInf;return true;
        },r=>{
            Check(r.BackupId==backup && r.BeforeInf=="oem1.inf","rollback prepares exact backed-up original identity");
            return "oem91.inf";
        });
        f.RestartWindows();
        Check(f.Row.Status=="RolledBackAfterRestart" && f.Row.BeforeInf=="oem1.inf" && f.Row.ActiveInf=="oem91.inf","restored alias verified after reboot without rewriting history");
        f.Active.Hash="wrong";Check(f.Row.Status=="Drift","restored alias still requires exact INF content");
        f=new Fixture();id=f.Ledger.Install(f.First,()=>{f.Target();return false;},backup);
        Reject<IOException>(()=>f.Ledger.Rollback(id,c=>{throw new Exception("Unexpected native rollback");},r=>{throw new IOException("Backup corrupted");}),"failed backup recovery cannot bind");
        Check(f.Row.Status=="Installed" && f.Row.RollbackAvailable,"failed backup recovery preserves previous journal state");
        Console.WriteLine("Passed "+count+" driver journal checks.");
        return count;
    }
#if DRIVER_JOURNAL_TEST_MAIN
    public static void Main() { Run(); }
#endif
}
