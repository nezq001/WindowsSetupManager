using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Wsm
{
    // Values correspond to SERVICE_STATUS_PROCESS.dwCurrentState.
    public enum ServiceRuntimeState { Stopped=1, StartPending=2, StopPending=3, Running=4, ContinuePending=5, PausePending=6, Paused=7 }

    public sealed class ServiceRuntimeObservation
    {
        public ServiceRuntimeState State {get;set;}
        public bool CanStop {get;set;}
        public uint ProcessId {get;set;}
        public long ProcessCreationFileTime {get;set;}
        public uint Win32ExitCode {get;set;}
        public uint ServiceExitCode {get;set;}

        internal bool HasRunningIdentity
        {
            get{return State==ServiceRuntimeState.Running && ProcessId!=0 && ProcessCreationFileTime>0;}
        }
        internal bool SameRunningInstance(ServiceRuntimeObservation other)
        {
            return other!=null && HasRunningIdentity && other.HasRunningIdentity &&
                ProcessId==other.ProcessId && ProcessCreationFileTime==other.ProcessCreationFileTime;
        }
        internal bool MatchesPreview(ServiceRuntimeObservation other)
        {
            return other!=null && State==other.State &&
                (State==ServiceRuntimeState.Stopped || (CanStop==other.CanStop && SameRunningInstance(other)));
        }
        internal bool MatchesRecord(ServiceRuntimeObservation other)
        {
            return other!=null && State==other.State && CanStop==other.CanStop && ProcessId==other.ProcessId &&
                ProcessCreationFileTime==other.ProcessCreationFileTime && Win32ExitCode==other.Win32ExitCode &&
                ServiceExitCode==other.ServiceExitCode;
        }
    }

    public sealed class ServiceRuntimeBackup
    {
        public int Version {get;set;}
        public string Id {get;set;}
        public long? CreatedUtcTicks {get;set;}
        [ScriptIgnore]
        public DateTime? CreatedUtc {get{return ServiceManager.CreationUtc(CreatedUtcTicks);}}
        public ServiceSnapshot Configuration {get;set;}
        public ServiceRuntimeObservation Original {get;set;}
        public ServiceRuntimeState Target {get;set;}
        public ServiceRuntimeObservation VerifiedTarget {get;set;}
        public bool RestorePending {get;set;}

        internal bool Matches(ServiceRuntimeBackup other)
        {
            return other!=null && Version==other.Version && Id==other.Id && CreatedUtcTicks==other.CreatedUtcTicks &&
                Target==other.Target && RestorePending==other.RestorePending &&
                Configuration.Matches(other.Configuration) && Original.MatchesRecord(other.Original) &&
                (VerifiedTarget==null?other.VerifiedTarget==null:VerifiedTarget.MatchesRecord(other.VerifiedTarget));
        }
        internal ServiceRuntimeBackup WithVerifiedTarget(ServiceRuntimeObservation observation)
        {
            var copy=(ServiceRuntimeBackup)MemberwiseClone();
            copy.VerifiedTarget=observation;
            return copy;
        }
        internal ServiceRuntimeBackup WithRestorePending()
        {
            var copy=(ServiceRuntimeBackup)MemberwiseClone();
            copy.Version=2;
            copy.RestorePending=true;
            return copy;
        }
    }

    internal interface IServiceRuntimeSession : IDisposable
    {
        ServiceSnapshot Read();
        string[] Dependents();
        ServiceRuntimeObservation Observe();
        void Transition(ServiceRuntimeState target);
    }

    internal interface IServiceRuntimeBackend
    {
        IServiceRuntimeSession OpenRuntime(string name,bool writable);
    }

    internal interface IServiceRuntimeStore
    {
        ServiceRuntimeBackup Load(string name);
        void Save(ServiceRuntimeBackup backup);
        void VerifyTarget(ServiceRuntimeBackup backup,ServiceRuntimeObservation observation);
        void BeginRestore(ServiceRuntimeBackup backup);
        void Remove(ServiceRuntimeBackup backup);
    }

    public static class ServiceRuntimeManager
    {
        private static readonly TimeSpan WaitTimeout=TimeSpan.FromSeconds(25);

        internal static bool Stable(ServiceRuntimeState state)
        {
            return state==ServiceRuntimeState.Running || state==ServiceRuntimeState.Stopped;
        }
        private static bool Pending(ServiceRuntimeState state)
        {
            return state==ServiceRuntimeState.StartPending || state==ServiceRuntimeState.StopPending ||
                state==ServiceRuntimeState.PausePending || state==ServiceRuntimeState.ContinuePending;
        }
        internal static ServiceRuntimeState Opposite(ServiceRuntimeState state)
        {
            if(!Stable(state))throw new InvalidOperationException("Service is not in a stable running or stopped state.");
            return state==ServiceRuntimeState.Running?ServiceRuntimeState.Stopped:ServiceRuntimeState.Running;
        }
        internal static bool HasBackup(string name){return new RegistryRuntimeBackups().Load(name)!=null;}

        internal static string RecoveryStatus(ServiceRuntimeBackup backup,ServiceSnapshot configuration,ServiceRuntimeObservation observation)
        {
            if(backup==null)return "";
            if(!backup.Configuration.Matches(configuration) || observation==null)return "Conflict";
            if(observation.State==backup.Original.State)return "Original";
            if(Pending(observation.State))return "Pending";
            if(observation.State!=backup.Target)return "Conflict";
            // Shared-host PID and creation time cannot identify a service instance.
            // Legacy shared-process intents remain visible, with finalization only
            // when the exact original configuration and state are observed.
            if(!OwnProcess(configuration))return "Unavailable";
            if(backup.Target==ServiceRuntimeState.Running && backup.VerifiedTarget!=null &&
                !backup.VerifiedTarget.SameRunningInstance(observation))return "Conflict";
            // An unverified forward target or a previous incomplete inverse
            // request must not cause another control against ambiguous state.
            if(backup.VerifiedTarget==null||backup.RestorePending)return "Unverified";
            return "Changed";
        }

        internal static bool OwnProcess(ServiceSnapshot configuration)
        {
            return configuration!=null&&configuration.ServiceType==0x10;
        }
        private static bool ReversibleConfiguration(ServiceSnapshot configuration)
        {
            return OwnProcess(configuration)&&LegacyReversibleConfiguration(configuration);
        }
        private static bool LegacyReversibleConfiguration(ServiceSnapshot configuration)
        {
            return ServiceManager.Supported(configuration) && configuration.Mode!=ServiceStartupMode.Disabled &&
                String.IsNullOrEmpty(configuration.LoadGroup);
        }
        private static bool ActionableObservation(ServiceRuntimeObservation status)
        {
            return status!=null && Stable(status.State) &&
                (status.State==ServiceRuntimeState.Stopped || (status.CanStop && status.HasRunningIdentity));
        }
        internal static void ValidateBackup(ServiceRuntimeBackup backup,string name)
        {
            Guid id;
            if(backup==null || (backup.Version!=1&&backup.Version!=2) ||
                (backup.RestorePending&&(backup.Version!=2||backup.VerifiedTarget==null)) ||
                !ServiceManager.ValidCreationTicks(backup.CreatedUtcTicks) ||
                !Guid.TryParseExact(backup.Id,"N",out id) || id==Guid.Empty ||
                !LegacyReversibleConfiguration(backup.Configuration) ||
                !String.Equals(name,backup.Configuration.Name,StringComparison.OrdinalIgnoreCase) ||
                !ActionableObservation(backup.Original) || backup.Target!=Opposite(backup.Original.State) ||
                (backup.VerifiedTarget!=null && (!ActionableObservation(backup.VerifiedTarget) || backup.VerifiedTarget.State!=backup.Target)))
                throw new InvalidDataException("Invalid service runtime backup.");
        }

        public static string Apply(ServiceSnapshot configuration,ServiceRuntimeObservation observation,ServiceRuntimeState target,bool en)
        {
            return Apply(configuration,observation,target,en,CancellationToken.None);
        }
        public static string Apply(ServiceSnapshot configuration,ServiceRuntimeObservation observation,ServiceRuntimeState target,bool en,
            CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            return ServiceManager.Locked(()=>{
                ApplyCore(new NativeServiceBackend(),new RegistryRuntimeBackups(),ServiceManager.HasStartupBackup,
                    configuration,observation,target,WaitTimeout,cancellation);
                return en?"Service runtime state changed and verified. The original state is saved for recovery.":
                    "Состояние службы изменено и проверено. Исходное состояние сохранено для восстановления.";
            });
        }
        public static string Restore(ServiceRuntimeBackup preview,bool en)
        {
            return Restore(preview,preview==null?null:preview.Configuration,preview==null?null:preview.Original,
                ServiceRestoreIntent.FinalizeOriginal,en);
        }
        public static string Restore(ServiceRuntimeBackup preview,ServiceSnapshot approvedConfiguration,
            ServiceRuntimeObservation approvedObservation,ServiceRestoreIntent intent,bool en)
        {
            return Restore(preview,approvedConfiguration,approvedObservation,intent,en,CancellationToken.None);
        }
        public static string Restore(ServiceRuntimeBackup preview,ServiceSnapshot approvedConfiguration,
            ServiceRuntimeObservation approvedObservation,ServiceRestoreIntent intent,bool en,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            return ServiceManager.Locked(()=>{
                RestoreCore(new NativeServiceBackend(),new RegistryRuntimeBackups(),ServiceManager.HasStartupBackup,
                    preview,approvedConfiguration,approvedObservation,intent,WaitTimeout,cancellation);
                return en?"Original service runtime state verified and recovery finalized.":
                    "Исходное состояние службы проверено. Восстановление завершено.";
            });
        }

        private static void RequireNoStartupBackup(Func<string,bool> hasStartupBackup,string name)
        {
            if(hasStartupBackup(name))throw new InvalidOperationException("Restore the existing startup-mode backup before changing the service runtime state.");
        }

        internal static void ApplyCore(IServiceRuntimeBackend backend,IServiceRuntimeStore store,Func<string,bool> hasStartupBackup,
            ServiceSnapshot configuration,ServiceRuntimeObservation observation,ServiceRuntimeState target,TimeSpan timeout,
            CancellationToken cancellation=default(CancellationToken))
        {
            cancellation.ThrowIfCancellationRequested();
            if(!ReversibleConfiguration(configuration) || !ActionableObservation(observation) || target!=Opposite(observation.State))
                throw new InvalidOperationException("Unsupported runtime selection, startup mode or service state.");
            RequireNoStartupBackup(hasStartupBackup,configuration.Name);
            using(var service=backend.OpenRuntime(configuration.Name,true)){
                if(store.Load(configuration.Name)!=null)throw new InvalidOperationException("Restore the existing service runtime backup first.");
                CheckReady(backend,service,configuration,observation,cancellation);
                cancellation.ThrowIfCancellationRequested();
                var backup=new ServiceRuntimeBackup{Version=2,Id=Guid.NewGuid().ToString("N"),CreatedUtcTicks=DateTime.UtcNow.Ticks,Configuration=configuration,
                    Original=observation,Target=target};
                store.Save(backup);
                cancellation.ThrowIfCancellationRequested();
                RequireNoStartupBackup(hasStartupBackup,configuration.Name);
                if(!backup.Matches(store.Load(configuration.Name)))
                    throw new IOException("Service runtime backup differs from the saved recovery intent.");
                CheckReady(backend,service,configuration,observation,cancellation);
                cancellation.ThrowIfCancellationRequested();
                service.Transition(target);
                var verified=WaitForState(service,configuration,target,timeout,cancellation);
                store.VerifyTarget(backup,verified);
                if(!backup.WithVerifiedTarget(verified).Matches(store.Load(configuration.Name)))
                    throw new IOException("Verified runtime observation could not be read from the recovery journal.");
            }
        }

        internal static void RestoreCore(IServiceRuntimeBackend backend,IServiceRuntimeStore store,Func<string,bool> hasStartupBackup,
            ServiceRuntimeBackup preview,ServiceSnapshot approvedConfiguration,ServiceRuntimeObservation approvedObservation,
            ServiceRestoreIntent intent,TimeSpan timeout,CancellationToken cancellation=default(CancellationToken))
        {
            cancellation.ThrowIfCancellationRequested();
            if(preview==null || preview.Configuration==null)throw new InvalidOperationException("Invalid service runtime recovery selection.");
            string name=preview.Configuration.Name;
            ValidateBackup(preview,name);
            string approvedStatus=RecoveryStatus(preview,approvedConfiguration,approvedObservation);
            if(!((intent==ServiceRestoreIntent.FinalizeOriginal&&approvedStatus=="Original")||
                (intent==ServiceRestoreIntent.ReverseVerifiedTarget&&approvedStatus=="Changed")))
                throw new InvalidOperationException("Service runtime recovery intent or approved observation is invalid. Refresh the list.");
            RequireNoStartupBackup(hasStartupBackup,name);
            var backup=store.Load(name);
            ValidateBackup(backup,name);
            if(!backup.Matches(preview))throw new InvalidOperationException("Service runtime backup changed. Refresh the list.");
            using(var service=backend.OpenRuntime(name,intent==ServiceRestoreIntent.ReverseVerifiedTarget)){
                var configuration=service.Read();
                var observed=service.Observe();
                string status=RecoveryStatus(backup,configuration,observed);
                if(status!="Original"&&status!="Changed")
                    throw new InvalidOperationException("Service configuration, process or runtime state differs from the saved recovery intent. Refresh and review.");
                if(status=="Changed"){
                    if(intent!=ServiceRestoreIntent.ReverseVerifiedTarget||!approvedConfiguration.Matches(configuration)||
                        !approvedObservation.MatchesPreview(observed))
                        throw new InvalidOperationException("Service runtime state changed since recovery was approved. Refresh the list.");
                    RequireNoStartupBackup(hasStartupBackup,name);
                    if(!backup.Matches(store.Load(name)))
                        throw new InvalidOperationException("Service runtime backup changed during recovery.");
                    CheckReady(backend,service,approvedConfiguration,approvedObservation,cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    // Durable reverse intent differentiates a failed or
                    // interrupted recovery request from a never-issued one.
                    store.BeginRestore(backup);
                    backup=backup.WithRestorePending();
                    cancellation.ThrowIfCancellationRequested();
                    RequireNoStartupBackup(hasStartupBackup,name);
                    if(!backup.Matches(store.Load(name)))
                        throw new IOException("Service runtime reverse intent could not be verified.");
                    CheckReady(backend,service,approvedConfiguration,approvedObservation,cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    service.Transition(backup.Original.State);
                    WaitForState(service,backup.Configuration,backup.Original.State,timeout,cancellation);
                }else cancellation.ThrowIfCancellationRequested();
                // A natural return to the original state, including after interruption, can
                // finalize without issuing another service control request.
                if(!backup.Matches(store.Load(name)))
                    throw new InvalidOperationException("Service runtime backup changed during recovery.");
                if(!backup.Configuration.Matches(service.Read()) || service.Observe().State!=backup.Original.State)
                    throw new IOException("Original runtime state could not be verified. The recovery backup is retained.");
                if(status=="Original")cancellation.ThrowIfCancellationRequested();
                store.Remove(backup);
                if(store.Load(name)!=null)throw new IOException("Service runtime recovery journal could not be finalized.");
            }
        }

        internal static void CheckReady(IServiceRuntimeBackend backend,IServiceRuntimeSession service,ServiceSnapshot configuration,
            ServiceRuntimeObservation observation,CancellationToken cancellation=default(CancellationToken))
        {
            cancellation.ThrowIfCancellationRequested();
            if(!ReversibleConfiguration(configuration) || !ActionableObservation(observation))
                throw new InvalidOperationException("Runtime controls require an enabled own-process allowlisted service in stable running or stopped state, with observable stop capability when running.");
            CheckCurrent(service,configuration,observation);
            CheckDependents(service);
            var dependencies=CheckDependencies(backend,configuration,cancellation);
            CheckDependents(service);
            RecheckDirectDependencies(backend,configuration,dependencies,cancellation);
            CheckCurrent(service,configuration,observation);
            cancellation.ThrowIfCancellationRequested();
        }

        private static void CheckDependents(IServiceRuntimeSession service)
        {
            var dependents=service.Dependents();
            if(dependents==null || dependents.Length!=0)
                throw new InvalidOperationException("Dependents prevent a reversible start or stop.");
        }

        private static void CheckCurrent(IServiceRuntimeSession service,ServiceSnapshot configuration,ServiceRuntimeObservation observation)
        {
            if(!configuration.Matches(service.Read()) || !observation.MatchesPreview(service.Observe()))
                throw new InvalidOperationException("Service configuration or runtime state changed. Refresh the preview.");
        }

        private sealed class DependencyObservation
        {
            internal ServiceSnapshot Configuration;
            internal ServiceRuntimeObservation Runtime;
        }
        private static DependencyObservation ReadDependency(IServiceRuntimeBackend backend,string name)
        {
            using(var dependency=backend.OpenRuntime(name,false)){
                var current=dependency.Read();
                var observation=dependency.Observe();
                if(current==null || !String.Equals(current.Name,name,StringComparison.OrdinalIgnoreCase) ||
                    current.Dependencies==null || observation==null || observation.State!=ServiceRuntimeState.Running)
                    throw new InvalidOperationException("Configured dependency is unavailable or not already running: "+name);
                return new DependencyObservation{Configuration=current,Runtime=observation};
            }
        }
        private static Dictionary<string,DependencyObservation> CheckDependencies(IServiceRuntimeBackend backend,ServiceSnapshot configuration,
            CancellationToken cancellation)
        {
            var observed=new Dictionary<string,DependencyObservation>(StringComparer.OrdinalIgnoreCase);
            var active=new HashSet<string>(StringComparer.OrdinalIgnoreCase){configuration.Name};
            foreach(string name in configuration.Dependencies)
                CheckDependencyGraph(backend,name,active,observed,cancellation);
            return observed;
        }
        private static void CheckDependencyGraph(IServiceRuntimeBackend backend,string name,HashSet<string> active,
            Dictionary<string,DependencyObservation> observed,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            // SCM encodes load-order groups with a '+' prefix. A cyclic or
            // ambiguous configured dependency cannot support a safe preflight.
            if(String.IsNullOrWhiteSpace(name)||name.StartsWith("+",StringComparison.Ordinal))
                throw new InvalidOperationException("An uncertain load-order group or dependency prevents reversible runtime control.");
            if(active.Contains(name))throw new InvalidOperationException("A cyclic service dependency prevents reversible runtime control.");
            if(observed.ContainsKey(name))return;
            if(observed.Count>=128)throw new InvalidOperationException("The service dependency graph is too large to verify.");
            var dependency=ReadDependency(backend,name);
            observed.Add(name,dependency);
            active.Add(name);
            foreach(string nested in dependency.Configuration.Dependencies)
                CheckDependencyGraph(backend,nested,active,observed,cancellation);
            active.Remove(name);
        }
        private static void RecheckDirectDependencies(IServiceRuntimeBackend backend,ServiceSnapshot configuration,
            Dictionary<string,DependencyObservation> observed,CancellationToken cancellation)
        {
            foreach(string name in configuration.Dependencies.Distinct(StringComparer.OrdinalIgnoreCase)){
                cancellation.ThrowIfCancellationRequested();
                var initial=observed[name];
                var current=ReadDependency(backend,name);
                if(!initial.Configuration.Matches(current.Configuration)||
                    (initial.Runtime.HasRunningIdentity&&!initial.Runtime.SameRunningInstance(current.Runtime)))
                    throw new InvalidOperationException("Configured dependency changed during verification: "+name);
            }
        }

        private static ServiceRuntimeObservation WaitForState(IServiceRuntimeSession service,ServiceSnapshot configuration,
            ServiceRuntimeState target,TimeSpan timeout,CancellationToken cancellation)
        {
            var watch=Stopwatch.StartNew();
            var expectedPending=target==ServiceRuntimeState.Running?ServiceRuntimeState.StartPending:ServiceRuntimeState.StopPending;
            while(true){
                cancellation.ThrowIfCancellationRequested();
                if(!configuration.Matches(service.Read()))
                    throw new IOException("Service configuration changed after the control request. The recovery backup is retained.");
                var current=service.Observe();
                if(current.State==target && ActionableObservation(current)){
                    if(!configuration.Matches(service.Read()))
                        throw new IOException("Service configuration changed during final runtime verification. The recovery backup is retained.");
                    var confirmation=service.Observe();
                    if(current.MatchesPreview(confirmation)){
                        cancellation.ThrowIfCancellationRequested();
                        return confirmation;
                    }
                }else if(current.State==ServiceRuntimeState.Stopped && target==ServiceRuntimeState.Running && current.Win32ExitCode!=0){
                    throw new IOException("Service stopped with exit code "+current.Win32ExitCode+" (service code "+current.ServiceExitCode+"). The recovery backup is retained.");
                }else if(current.State!=target && current.State!=expectedPending && current.State!=Opposite(target)){
                    throw new IOException("Unexpected service transition: "+current.State+". The recovery backup is retained.");
                }
                if(watch.Elapsed>=timeout)
                    throw new TimeoutException("Service did not reach a verifiable "+target+" state within the wait limit. The recovery backup is retained.");
                if(cancellation.WaitHandle.WaitOne(150))cancellation.ThrowIfCancellationRequested();
            }
        }

        internal sealed class RegistryRuntimeBackups : IServiceRuntimeStore
        {
            private const string JournalPath=@"SOFTWARE\WindowsSetupManager\ServiceRuntimeTransactions";
            private static JavaScriptSerializer Serializer(){return new JavaScriptSerializer{MaxJsonLength=65536,RecursionLimit=10};}

            internal static ServiceRuntimeBackup Decode(string value,string name)
            {
                if(String.IsNullOrEmpty(value)||value.Length>65536)throw new InvalidDataException("Invalid service runtime backup size.");
                var serializer=Serializer();
                ServiceRuntimeBackup backup;
                try{backup=serializer.Deserialize<ServiceRuntimeBackup>(value);}
                catch(ArgumentException error){throw new InvalidDataException("Invalid service runtime backup JSON.",error);}
                catch(InvalidOperationException error){throw new InvalidDataException("Invalid service runtime backup JSON.",error);}
                ValidateBackup(backup,name);
                bool canonical=StrictJournalJson.Equivalent(value,serializer.Serialize(backup));
                if(!canonical&&!backup.CreatedUtcTicks.HasValue){
                    canonical=StrictJournalJson.Equivalent(value,serializer.Serialize(new {backup.Version,backup.Id,backup.Configuration,backup.Original,
                        backup.Target,backup.VerifiedTarget,backup.RestorePending}));
                    if(!canonical&&backup.Version==1)
                        canonical=StrictJournalJson.Equivalent(value,serializer.Serialize(new {backup.Version,backup.Id,backup.Configuration,backup.Original,
                            backup.Target,backup.VerifiedTarget}));
                }
                if(!canonical)throw new InvalidDataException("Noncanonical service runtime backup JSON.");
                return backup;
            }
            public ServiceRuntimeBackup Load(string name)
            {
                if(!ServiceManager.Optional(name))throw new InvalidOperationException("Unsupported service runtime backup name.");
                using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                using(var journal=root.OpenSubKey(JournalPath)){
                    if(journal==null || !journal.GetValueNames().Contains(name,StringComparer.OrdinalIgnoreCase))return null;
                    if(journal.GetValueKind(name)!=RegistryValueKind.String)throw new InvalidDataException("Invalid service runtime backup type.");
                    var value=(string)journal.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                    return Decode(value,name);
                }
            }
            public void Save(ServiceRuntimeBackup backup)
            {
                Write(null,backup);
            }
            public void VerifyTarget(ServiceRuntimeBackup backup,ServiceRuntimeObservation observation)
            {
                Write(backup,backup.WithVerifiedTarget(observation));
            }
            public void BeginRestore(ServiceRuntimeBackup backup)
            {
                if(backup.RestorePending||backup.VerifiedTarget==null)
                    throw new InvalidOperationException("Service runtime reverse intent is unsupported.");
                Write(backup,backup.WithRestorePending());
            }
            private void Write(ServiceRuntimeBackup expected,ServiceRuntimeBackup backup)
            {
                string name=backup.Configuration.Name;
                ValidateBackup(backup,name);
                using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                using(var journal=root.CreateSubKey(JournalPath)){
                    var current=Load(name);
                    if(expected==null?current!=null:!expected.Matches(current))
                        throw new InvalidOperationException("Service runtime backup changed.");
                    journal.SetValue(name,Serializer().Serialize(backup),RegistryValueKind.String);
                    Flush(journal);
                }
                if(!backup.Matches(Load(name)))throw new IOException("Service runtime backup readback failed.");
            }
            public void Remove(ServiceRuntimeBackup backup)
            {
                string name=backup.Configuration.Name;
                using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                using(var journal=root.OpenSubKey(JournalPath,true)){
                    if(!backup.Matches(Load(name)))throw new InvalidOperationException("Service runtime backup changed.");
                    journal.DeleteValue(name,true);
                    Flush(journal);
                }
            }
            private static void Flush(RegistryKey journal)
            {
                int error=RegFlushKey(journal.Handle);
                if(error!=0)throw new Win32Exception(error);
            }
            [DllImport("advapi32.dll")]
            private static extern int RegFlushKey(Microsoft.Win32.SafeHandles.SafeRegistryHandle key);
        }
    }
}
