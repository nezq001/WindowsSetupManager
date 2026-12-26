using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Wsm
{
    public sealed class DriverJournalRecord
    {
        public Guid Id;
        public Guid? BackupId;
        public long Sequence;
        public string CreatedUtc, StartedUtc, BootUtc, Phase, Error, RestoredInf;
        public bool NeedReboot;
        public DriverCandidate Selection;

        [ScriptIgnore] public string Instance { get { return Selection.Instance; } }
        [ScriptIgnore] public string BeforeInf { get { return Selection.CurrentInf; } }
        [ScriptIgnore] public string TargetInf { get { return Selection.Inf; } }
        // Derived from a fresh observation. Never persisted, including on application startup.
        [ScriptIgnore] public string Status, ActiveInf, ObservationError;
        [ScriptIgnore] public bool RollbackAvailable;
        [ScriptIgnore] public uint? ProblemCode;
    }

    internal sealed class ObservedDriver
    {
        internal bool Present;
        internal string Inf, Hash, Section, Version, Provider, ClassGuid;
        internal uint? ProblemCode;
    }

    internal interface IDriverJournalStore
    {
        DriverJournalRecord[] Read();
        void Save(DriverJournalRecord record);
    }

    internal sealed class RegistryDriverJournal : IDriverJournalStore
    {
        private const string Path = @"SOFTWARE\WindowsSetupManager\DriverTransactions";
        // Publication survives a cancelled or failed binding. Never use this log as a rollback ticket.
        private const string StagePath=@"SOFTWARE\WindowsSetupManager\DriverPublication";
        internal static void RecordPublication(string entry,bool completed){
            using(var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
            using(var key=machine.CreateSubKey(StagePath)){
                var entries=key.GetValue("Recent") as string[]??new string[0];
                key.SetValue("Recent",new[]{entry}.Concat(entries.Skip(completed?1:0)).Take(32).ToArray(),RegistryValueKind.MultiString);
                key.Flush();
            }
        }
        internal static string PublicationReport(bool en){
            using(var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
            using(var key=machine.OpenSubKey(StagePath,false)){
                var entries=key==null?null:key.GetValue("Recent") as string[];
                if(entries==null||entries.Length==0)return en?"No publications recorded.":"Записей о подготовке пока нет.";
                return String.Join(Environment.NewLine+Environment.NewLine,entries.Take(32).Select(entry=>{
                    var parts=entry.Split('|');
                    if(parts.Length!=4||entry.Length>256)throw new InvalidDataException("Invalid publication record.");
                    return parts[0]+"   "+parts[1]+Environment.NewLine+"SHA-256   "+parts[2]+Environment.NewLine+
                        (parts[3]=="?"?(en?"Publication unconfirmed. Check the Driver Store.":"Публикация не подтверждена. Проверьте Driver Store."):
                        (en?"Verified in Driver Store • ":"Проверено в Driver Store • ")+parts[3]);
                }));
            }
        }
        internal static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength=65536, RecursionLimit=6 };
        }
        public DriverJournalRecord[] Read()
        {
            using (var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
            using (var key=machine.OpenSubKey(Path,false)) {
                if (key==null) return new DriverJournalRecord[0];
                var result=new List<DriverJournalRecord>();
                foreach (string name in key.GetValueNames()) {
                    Guid id;
                    if (!Guid.TryParseExact(name,"D",out id) || key.GetValueKind(name)!=RegistryValueKind.String)
                        throw new InvalidDataException("Invalid driver journal entry.");
                    string json=(string)key.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                    var record=Serializer().Deserialize<DriverJournalRecord>(json);
                    if (record==null || record.Id!=id || record.Selection==null || record.Sequence<=0)
                        throw new InvalidDataException("Invalid driver journal identity.");
                    result.Add(record);
                }
                return result.OrderByDescending(r=>r.Sequence).ToArray();
            }
        }
        public void Save(DriverJournalRecord record)
        {
            string json=Serializer().Serialize(record);
            using (var machine=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
            using (var key=machine.CreateSubKey(Path)) {
                key.SetValue(record.Id.ToString("D"),json,RegistryValueKind.String);
                key.Flush();
            }
        }
    }

    internal sealed class DriverOperationLock : IDisposable
    {
        private readonly Mutex mutex;
        public DriverOperationLock()
        {
            mutex=new Mutex(false,@"Global\WindowsSetupManager.DriverOperations.v1");
            try {
                if (!mutex.WaitOne(0)) throw new InvalidOperationException("Another driver operation is in progress.");
            } catch (AbandonedMutexException) {
                // The previous process exited with the mutex held. Re-read its durable intent.
            } catch { mutex.Dispose(); throw; }
        }
        public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
    }

    internal sealed class DriverLedger
    {
        private readonly IDriverJournalStore store;
        private readonly Func<DateTime> boot,now;
        private readonly Func<string,ObservedDriver> read;
        private readonly Func<IDisposable> acquire;
        internal DriverLedger(IDriverJournalStore store, Func<DateTime> boot, Func<string,ObservedDriver> read,
                              Func<DateTime> now, Func<IDisposable> acquire)
        { this.store=store; this.boot=boot; this.read=read; this.now=now; this.acquire=acquire; }

        private static string Stamp(DateTime value)
        { return value.ToUniversalTime().ToString("o",CultureInfo.InvariantCulture); }
        private static DateTime Parse(string value)
        { return DateTime.ParseExact(value,"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind).ToUniversalTime(); }
        private static bool Same(string a,string b)
        { return !String.IsNullOrWhiteSpace(a) && String.Equals(a,b,StringComparison.OrdinalIgnoreCase); }
        private static bool IsActive(ObservedDriver active,DriverCandidate selection,bool target)
        {
            if (!active.Present || !Same(active.ClassGuid,selection.ClassGuid)) return false;
            return Same(active.Inf,target?selection.Inf:selection.CurrentInf)
                && Same(active.Hash,target?selection.Hash:selection.CurrentHash)
                && Same(active.Section,target?selection.Section:selection.CurrentSection)
                && Same(active.Version,target?selection.Version:selection.CurrentVersion)
                && Same(active.Provider,target?selection.Provider:selection.CurrentProvider);
        }
        internal DriverJournalRecord[] Records()
        {
            var rows=store.Read().OrderByDescending(r=>r.Sequence).ToArray();
            if (rows.Length==0) return rows;
            DateTime booted=default(DateTime);
            string bootError=null;
            try { booted=boot(); } catch (Exception ex) { bootError=ex.Message; }
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows) {
                if (!seen.Add(row.Instance)) { row.Status="Superseded"; continue; }
                try {
                    if (bootError!=null) throw new InvalidOperationException(bootError);
                    Observe(row,read(row.Instance),booted);
                } catch (Exception ex) { row.Status="Unavailable"; row.ObservationError=ex.Message; row.RollbackAvailable=false; }
            }
            return rows;
        }

        private static bool Restarted(DriverJournalRecord row,DateTime booted)
        {
            return booted>=Parse(row.StartedUtc) && booted>Parse(row.BootUtc).AddSeconds(1);
        }

        private static bool IsAccepted(DriverJournalRecord row)
        { return row.Phase=="InstallAccepted" || row.Phase=="RollbackAccepted"; }

        private static void Observe(DriverJournalRecord row,ObservedDriver active,DateTime booted)
        {
            row.ActiveInf=active.Inf;
            row.ProblemCode=active.ProblemCode;
            row.RollbackAvailable=false;
            if (!active.Present) { row.Status="Missing"; return; }
            bool target=IsActive(active,row.Selection,true);
            bool original=IsActive(active,row.Selection,false) || (!String.IsNullOrEmpty(row.RestoredInf) &&
                IsActive(active,row.Selection.WithOriginalInf(row.RestoredInf),false));
            if (!target && !original) { row.Status="Drift"; return; }

            // WMI may report slightly different boot times between queries. Require the new
            // boot to be later than the operation as well as distinct from the original boot.
            bool restarted=Restarted(row,booted);
            bool restoring=row.Phase=="RollingBack" || row.Phase=="RollbackAccepted" || row.Phase=="RollbackFailed";
            bool accepted=IsAccepted(row);
            if (!accepted && !restoring && row.Phase!="Installing" && row.Phase!="InstallFailed")
                throw new InvalidDataException("Unknown driver journal phase.");
            if (row.NeedReboot && !restarted) { row.Status="PendingRestart"; return; }
            if (!accepted && !restarted) { row.Status="Uncertain"; return; }

            row.RollbackAvailable=target;
            if (restoring && target) { row.Status="RollbackNotApplied"; return; }
            if (!restoring && original) { row.Status="InstallNotApplied"; return; }
            if (!active.ProblemCode.HasValue) { row.Status="HealthUnknown"; return; }
            if (active.ProblemCode.Value!=0) { row.Status="DeviceProblem"; return; }
            if (restoring) row.Status=restarted?"RolledBackAfterRestart":"RolledBack";
            else row.Status=restarted?"InstalledAfterRestart":"Installed";
        }

        private void CheckInstall(DriverCandidate selection,DriverJournalRecord[] all,DateTime booted)
        {
            var latest=all.Where(r=>Same(r.Instance,selection.Instance)).OrderByDescending(r=>r.Sequence).FirstOrDefault();
            var active=read(selection.Instance);
            if (!IsActive(active,selection,false) || active.ProblemCode!=0)
                throw new InvalidOperationException("The original driver or device health changed. Refresh the selection.");
            if (latest!=null) {
                Observe(latest,active,booted);
                if (!Restarted(latest,booted) && (latest.NeedReboot || !IsAccepted(latest)))
                    throw new InvalidOperationException("Restart and verify the preceding driver operation first.");
            }
        }

        internal void ValidateInstall(DriverCandidate selection)
        {
            using (acquire()) CheckInstall(selection,store.Read(),boot());
        }

        internal Guid Install(DriverCandidate selection, Func<bool> install,Guid? backupId=null)
        {
            if (selection==null || install==null) throw new ArgumentNullException();
            using (acquire()) {
                var all=store.Read();
                var booted=boot();
                CheckInstall(selection,all,booted);
                string timestamp=Stamp(now());
                var row=new DriverJournalRecord {
                    Id=Guid.NewGuid(),Sequence=checked(all.Select(r=>r.Sequence).DefaultIfEmpty().Max()+1),
                    CreatedUtc=timestamp,StartedUtc=timestamp,BootUtc=Stamp(booted),Selection=selection,Phase="Installing",BackupId=backupId
                };
                Apply(row,install,"InstallAccepted","InstallFailed");
                return row.Id;
            }
        }

        internal void Rollback(Guid id, Func<DriverCandidate,bool> restore,Func<DriverJournalRecord,string> prepare=null)
        {
            if (restore==null) throw new ArgumentNullException("restore");
            using (acquire()) {
                var rows=store.Read();
                var row=rows.Single(r=>r.Id==id);
                if (rows.Any(r=>r.Sequence>row.Sequence && Same(r.Instance,row.Instance)))
                    throw new InvalidOperationException("A newer driver operation exists.");
                var booted=boot();
                Observe(row,read(row.Instance),booted);
                if (!row.RollbackAvailable)
                    throw new InvalidOperationException("Rollback is unavailable: "+row.Status);
                // Preparation may restore the verified original package to Driver Store
                // with a new published INF. Keep the historical identity and persist
                // the new name in the intent before binding it to the device.
                if(prepare!=null) {
                    string inf=prepare(row);
                    if(String.IsNullOrEmpty(inf) || System.IO.Path.GetFileName(inf)!=inf ||
                        !inf.EndsWith(".inf",StringComparison.OrdinalIgnoreCase) || Same(inf,row.TargetInf))
                        throw new InvalidDataException("Invalid restored INF name.");
                    row.RestoredInf=inf;
                }
                var selection=String.IsNullOrEmpty(row.RestoredInf)?row.Selection:row.Selection.WithOriginalInf(row.RestoredInf);
                row.StartedUtc=Stamp(now()); row.BootUtc=Stamp(booted); row.Phase="RollingBack"; row.NeedReboot=false; row.Error=null;
                Apply(row,()=>restore(selection),"RollbackAccepted","RollbackFailed");
            }
        }
        private void Apply(DriverJournalRecord row,Func<bool> change,string accepted,string failed)
        {
            store.Save(row);
            try { row.NeedReboot=change(); }
            catch (Exception ex) {
                row.Phase=failed; row.Error=ex.GetBaseException().Message;
                if (row.Error.Length>1500) row.Error=row.Error.Substring(0,1500);
                store.Save(row);
                throw;
            }
            row.Phase=accepted; store.Save(row);
        }
    }
    public static class DriverJournal
    {
        private static DriverLedger Ledger()
        {
            return new DriverLedger(new RegistryDriverJournal(),BootTime,ReadActive,
                ()=>DateTime.UtcNow,()=>new DriverOperationLock());
        }
        // Pin the installed published INF and devnode status on the same device instance.
        internal static DateTime BootTime()
        {
            using (var search=new ManagementObjectSearcher(@"root\cimv2","SELECT LastBootUpTime FROM Win32_OperatingSystem"))
            using (var rows=search.Get()) {
                foreach (ManagementObject row in rows) using (row) {
                    return ManagementDateTimeConverter.ToDateTime((string)row["LastBootUpTime"]).ToUniversalTime();
                }
            }
            throw new InvalidOperationException("Windows boot time is unavailable.");
        }
        public static DriverJournalRecord[] Records() { return Ledger().Records(); }
        public static DriverJournalRecord Get(Guid id) { return Records().Single(r=>r.Id==id); }
        public static bool CanRollback(DriverJournalRecord record) { return record!=null && record.RollbackAvailable; }
        internal static void ValidateInstall(DriverCandidate candidate) { Ledger().ValidateInstall(candidate); }
        public static Guid Install(DriverCandidate candidate,Func<bool> install,Guid? backupId=null)
        { return Ledger().Install(candidate,install,backupId); }
        public static void Rollback(Guid id,Func<DriverCandidate,bool> rollback)
        { Ledger().Rollback(id,rollback); }
        internal static void Rollback(Guid id,Func<DriverCandidate,bool> rollback,Func<DriverJournalRecord,string> prepare)
        { Ledger().Rollback(id,rollback,prepare); }
        internal static string Describe(string state,bool en)
        {
            switch (state) {
                case "Missing": return en?"Device is absent. Reconnect it and refresh.":"Устройство отсутствует. Подключите его и обновите отчёт.";
                case "Drift": return en?"Active INF or its identity differs from the recorded drivers.":"Активный INF или его идентификаторы отличаются от сохранённых.";
                case "Superseded": return en?"A newer transaction exists for this device.":"Для этого устройства есть более новая операция.";
                case "Unavailable": return en?"Verification unavailable.":"Проверка недоступна.";
                case "PendingRestart": return en?"Windows requested a restart. Verification is pending.":"Windows запросила перезагрузку. Проверка ожидает следующего запуска.";
                case "Uncertain": return en?"Operation failed or was interrupted. Restart and inspect the active INF.":"Ошибка или прерывание операции. Перезагрузите Windows и проверьте активный INF.";
                case "InstallNotApplied": return en?"Original INF remains active.":"Активен исходный INF.";
                case "RollbackNotApplied": return en?"Selected INF remains active after the rollback attempt.":"После попытки отката активен выбранный INF.";
                case "HealthUnknown": return en?"Expected INF active. PnP status unknown.":"Ожидаемый INF активен. Статус PnP неизвестен.";
                case "DeviceProblem": return en?"Expected INF active. Windows reports a device problem.":"Ожидаемый INF активен. Windows сообщает об ошибке устройства.";
                case "RolledBackAfterRestart": return en?"Original INF verified after restart; PnP healthy.":"После перезагрузки подтверждён исходный INF. Код PnP 0.";
                case "RolledBack": return en?"Original INF verified in this boot; PnP healthy.":"Исходный INF подтверждён в текущем сеансе. Код PnP 0.";
                case "InstalledAfterRestart": return en?"Selected INF verified after restart; PnP healthy.":"После перезагрузки подтверждён выбранный INF. Код PnP 0.";
                case "Installed": return en?"Selected INF verified in this boot; PnP healthy.":"Выбранный INF подтверждён в текущем сеансе. Код PnP 0.";
                default: throw new InvalidDataException("Unknown observation.");
            }
        }
        public static string Report(bool en)
        {
            var rows=Records();
            if (rows.Length==0) return en?"No driver transactions recorded.":"Операций с драйверами пока нет.";
            return String.Join(Environment.NewLine,rows.Select(row=>
                row.CreatedUtc+"   "+row.Selection.Name+"   "+row.Id+Environment.NewLine+
                row.Instance+Environment.NewLine+
                (en?"Original → selected INF: ":"Исходный → выбранный INF: ")+row.BeforeInf+" → "+row.TargetInf+
                Environment.NewLine+Describe(row.Status,en)+
                (!row.BackupId.HasValue?"":Environment.NewLine+(en?"Original driver backup: ":"Резервная копия исходного драйвера: ")+
                    Path.Combine(DriverBatch.BackupRoot,row.BackupId.Value.ToString("N")))+
                (String.IsNullOrEmpty(row.RestoredInf)||SameInf(row.RestoredInf,row.BeforeInf)?"":Environment.NewLine+(en?"Restored published INF: ":"Восстановленный INF: ")+row.RestoredInf)+
                (String.IsNullOrEmpty(row.ActiveInf)?"":(en?"   Active: ":"   Активный: ")+row.ActiveInf)+
                (row.ProblemCode.HasValue?"   PnP "+row.ProblemCode.Value:"")+
                (String.IsNullOrEmpty(row.Error)?"":Environment.NewLine+row.Error)+
                (String.IsNullOrEmpty(row.ObservationError)?"":Environment.NewLine+row.ObservationError)));
        }
        private static bool SameInf(string a,string b) { return String.Equals(a,b,StringComparison.OrdinalIgnoreCase); }
        private static object[] Values(string query,params string[] fields)
        {
            var options=new EnumerationOptions { ReturnImmediately=true,Rewindable=false,Timeout=TimeSpan.FromSeconds(15) };
            using (var reader=new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"),new ObjectQuery(query),options))
            using (var rows=reader.Get()) {
                object[] values=null;
                foreach (ManagementObject row in rows) using (row) {
                    if (values!=null) throw new InvalidOperationException("Ambiguous device instance.");
                    values=fields.Select(f=>row[f]).ToArray();
                }
                return values;
            }
        }
        internal static ObservedDriver ReadActive(string instance)
        {
            string match=" WHERE DeviceID='"+instance.Replace("\\","\\\\").Replace("'","\\'")+"'";
            var pnp=Values("SELECT Present,ConfigManagerErrorCode FROM Win32_PnPEntity"+match,
                "Present","ConfigManagerErrorCode");
            if (pnp==null || Object.Equals(pnp[0],false)) return new ObservedDriver { Present=false };
            if (!Object.Equals(pnp[0],true)) throw new InvalidOperationException("Device presence is unknown.");
            var active=DriverNative.GetActive(instance);
            if (!String.Equals(DriverNative.LiveInf(instance),active.Inf,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Configuration Manager and SetupAPI disagree on the active INF.");
            uint? code=pnp[1]==null?(uint?)null:Convert.ToUInt32(pnp[1],CultureInfo.InvariantCulture);
            if (active.ProblemCode<0 || (code.HasValue && code.Value!=(uint)active.ProblemCode)) code=null;
            return new ObservedDriver { Present=true, Inf=active.Inf, Hash=active.Hash, Section=active.Section,
                Version=active.Version, Provider=active.Provider, ClassGuid=active.ClassGuid, ProblemCode=code };
        }
    }
}
