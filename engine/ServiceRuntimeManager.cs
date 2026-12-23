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
        public ServiceSnapshot Configuration {get;set;}
        public ServiceRuntimeObservation Original {get;set;}
        public ServiceRuntimeState Target {get;set;}
        public ServiceRuntimeObservation VerifiedTarget {get;set;}

        internal bool Matches(ServiceRuntimeBackup other)
        {
            return other!=null && Version==other.Version && Id==other.Id && Target==other.Target &&
                Configuration.Matches(other.Configuration) && Original.MatchesRecord(other.Original) &&
                (VerifiedTarget==null?other.VerifiedTarget==null:VerifiedTarget.MatchesRecord(other.VerifiedTarget));
        }
        internal ServiceRuntimeBackup WithVerifiedTarget(ServiceRuntimeObservation observation)
        {
            var copy=(ServiceRuntimeBackup)MemberwiseClone();
            copy.VerifiedTarget=observation;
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
            // Without a durable target observation the current opposite state
            // may have been produced by a service trigger or another admin.
            if(backup.VerifiedTarget==null)return "Unverified";
            if(backup.Target==ServiceRuntimeState.Running &&
                !backup.VerifiedTarget.SameRunningInstance(observation))return "Conflict";
            return "Changed";
        }

        private static bool ReversibleConfiguration(ServiceSnapshot configuration)
        {
            return ServiceManager.Supported(configuration) && configuration.Mode!=ServiceStartupMode.Disabled &&
                String.IsNullOrEmpty(configuration.LoadGroup);
        }
        private static bool ActionableObservation(ServiceRuntimeObservation status)
        {
            return status!=null && Stable(status.State) &&
                (status.State==ServiceRuntimeState.Stopped || (status.CanStop && status.HasRunningIdentity));
        }
        private static void ValidateBackup(ServiceRuntimeBackup backup,string name)
        {
            Guid id;
            if(backup==null || backup.Version!=1 || !Guid.TryParseExact(backup.Id,"N",out id) || id==Guid.Empty ||
                !ReversibleConfiguration(backup.Configuration) ||
                !String.Equals(name,backup.Configuration.Name,StringComparison.OrdinalIgnoreCase) ||
                !ActionableObservation(backup.Original) || backup.Target!=Opposite(backup.Original.State) ||
                (backup.VerifiedTarget!=null && (!ActionableObservation(backup.VerifiedTarget) || backup.VerifiedTarget.State!=backup.Target)))
                throw new InvalidDataException("Invalid service runtime backup.");
        }

        public static string Apply(ServiceSnapshot configuration,ServiceRuntimeObservation observation,ServiceRuntimeState target,bool en)
        {
            return ServiceManager.Locked(()=>{
                ApplyCore(new NativeServiceBackend(),new RegistryRuntimeBackups(),ServiceManager.HasStartupBackup,
                    configuration,observation,target,WaitTimeout);
                return en?"Service runtime state changed and verified. The original state is saved for recovery.":
                    "Состояние службы изменено и проверено. Исходное состояние сохранено для восстановления.";
            });
        }
        public static string Restore(ServiceRuntimeBackup preview,bool en)
        {
            return ServiceManager.Locked(()=>{
                RestoreCore(new NativeServiceBackend(),new RegistryRuntimeBackups(),ServiceManager.HasStartupBackup,preview,WaitTimeout);
                return en?"Original service runtime state verified and recovery finalized.":
                    "Исходное состояние службы проверено. Восстановление завершено.";
            });
        }

        private static void RequireNoStartupBackup(Func<string,bool> hasStartupBackup,string name)
        {
            if(hasStartupBackup(name))throw new InvalidOperationException("Restore the existing startup-mode backup before changing the service runtime state.");
        }

        internal static void ApplyCore(IServiceRuntimeBackend backend,IServiceRuntimeStore store,Func<string,bool> hasStartupBackup,
            ServiceSnapshot configuration,ServiceRuntimeObservation observation,ServiceRuntimeState target,TimeSpan timeout)
        {
            if(!ReversibleConfiguration(configuration) || !ActionableObservation(observation) || target!=Opposite(observation.State))
                throw new InvalidOperationException("Unsupported runtime selection, startup mode or service state.");
            RequireNoStartupBackup(hasStartupBackup,configuration.Name);
            using(var service=backend.OpenRuntime(configuration.Name,true)){
                if(store.Load(configuration.Name)!=null)throw new InvalidOperationException("Restore the existing service runtime backup first.");
                CheckReady(backend,service,configuration,observation);
                var backup=new ServiceRuntimeBackup{Version=1,Id=Guid.NewGuid().ToString("N"),Configuration=configuration,
                    Original=observation,Target=target};
                store.Save(backup);
                RequireNoStartupBackup(hasStartupBackup,configuration.Name);
                CheckReady(backend,service,configuration,observation);
                if(!backup.Matches(store.Load(configuration.Name)))
                    throw new IOException("Service runtime backup differs from the saved recovery intent.");
                CheckCurrent(service,configuration,observation);
                service.Transition(target);
                var verified=WaitForState(service,configuration,target,timeout);
                store.VerifyTarget(backup,verified);
                if(!backup.WithVerifiedTarget(verified).Matches(store.Load(configuration.Name)))
                    throw new IOException("Verified runtime observation could not be read from the recovery journal.");
            }
        }

        internal static void RestoreCore(IServiceRuntimeBackend backend,IServiceRuntimeStore store,Func<string,bool> hasStartupBackup,
            ServiceRuntimeBackup preview,TimeSpan timeout)
        {
            if(preview==null || preview.Configuration==null)throw new InvalidOperationException("Invalid service runtime recovery selection.");
            string name=preview.Configuration.Name;
            ValidateBackup(preview,name);
            RequireNoStartupBackup(hasStartupBackup,name);
            var backup=store.Load(name);
            ValidateBackup(backup,name);
            if(!backup.Matches(preview))throw new InvalidOperationException("Service runtime backup changed. Refresh the list.");
            using(var service=backend.OpenRuntime(name,true)){
                var configuration=service.Read();
                var observed=service.Observe();
                string status=RecoveryStatus(backup,configuration,observed);
                if(status!="Original"&&status!="Changed")
                    throw new InvalidOperationException("Service configuration, process or runtime state differs from the saved recovery intent. Refresh and review.");
                if(status=="Changed"){
                    CheckReady(backend,service,backup.Configuration,observed);
                    RequireNoStartupBackup(hasStartupBackup,name);
                    if(!backup.Matches(store.Load(name)))
                        throw new InvalidOperationException("Service runtime backup changed during recovery.");
                    // Keep the same observed process and state through the final preflight.
                    CheckCurrent(service,backup.Configuration,observed);
                    service.Transition(backup.Original.State);
                    WaitForState(service,backup.Configuration,backup.Original.State,timeout);
                }
                // A natural return to the original state, including after interruption, can
                // finalize without issuing another service control request.
                if(!backup.Configuration.Matches(service.Read()) || service.Observe().State!=backup.Original.State)
                    throw new IOException("Original runtime state could not be verified. The recovery backup is retained.");
                store.Remove(backup);
                if(store.Load(name)!=null)throw new IOException("Service runtime recovery journal could not be finalized.");
            }
        }

        internal static void CheckReady(IServiceRuntimeBackend backend,IServiceRuntimeSession service,ServiceSnapshot configuration,
            ServiceRuntimeObservation observation)
        {
            if(!ReversibleConfiguration(configuration) || !ActionableObservation(observation))
                throw new InvalidOperationException("Runtime controls require an enabled allowlisted service in stable running or stopped state, with observable stop capability when running.");
            CheckCurrent(service,configuration,observation);
            CheckDependents(service);
            CheckDependencies(backend,configuration);
            CheckDependents(service);
            CheckCurrent(service,configuration,observation);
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

        private static void CheckDependencies(IServiceRuntimeBackend backend,ServiceSnapshot configuration)
        {
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase){configuration.Name};
            var next=new Queue<string>(configuration.Dependencies);
            while(next.Count>0){
                string name=next.Dequeue();
                // SCM encodes load-order groups with a '+' prefix. The selected
                // group member cannot be established by querying service names.
                if(String.IsNullOrWhiteSpace(name)||name.StartsWith("+",StringComparison.Ordinal))
                    throw new InvalidOperationException("An uncertain load-order group or dependency prevents reversible runtime control.");
                if(!seen.Add(name))continue;
                if(seen.Count>128)throw new InvalidOperationException("The service dependency graph is too large to verify.");
                using(var dependency=backend.OpenRuntime(name,false)){
                    var current=dependency.Read();
                    if(current==null || !String.Equals(current.Name,name,StringComparison.OrdinalIgnoreCase) ||
                        current.Dependencies==null || dependency.Observe().State!=ServiceRuntimeState.Running)
                        throw new InvalidOperationException("Configured dependency is unavailable or not already running: "+name);
                    foreach(string nested in current.Dependencies)next.Enqueue(nested);
                }
            }
        }

        private static ServiceRuntimeObservation WaitForState(IServiceRuntimeSession service,ServiceSnapshot configuration,
            ServiceRuntimeState target,TimeSpan timeout)
        {
            var watch=Stopwatch.StartNew();
            var expectedPending=target==ServiceRuntimeState.Running?ServiceRuntimeState.StartPending:ServiceRuntimeState.StopPending;
            while(true){
                if(!configuration.Matches(service.Read()))
                    throw new IOException("Service configuration changed after the control request. The recovery backup is retained.");
                var current=service.Observe();
                if(current.State==target && ActionableObservation(current)){
                    if(!configuration.Matches(service.Read()))
                        throw new IOException("Service configuration changed during final runtime verification. The recovery backup is retained.");
                    var confirmation=service.Observe();
                    if(current.MatchesPreview(confirmation))return confirmation;
                }else if(current.State==ServiceRuntimeState.Stopped && target==ServiceRuntimeState.Running && current.Win32ExitCode!=0){
                    throw new IOException("Service stopped with exit code "+current.Win32ExitCode+" (service code "+current.ServiceExitCode+"). The recovery backup is retained.");
                }else if(current.State!=target && current.State!=expectedPending && current.State!=Opposite(target)){
                    throw new IOException("Unexpected service transition: "+current.State+". The recovery backup is retained.");
                }
                if(watch.Elapsed>=timeout)
                    throw new TimeoutException("Service did not reach a verifiable "+target+" state within the wait limit. The recovery backup is retained.");
                Thread.Sleep(150);
            }
        }

        internal sealed class RegistryRuntimeBackups : IServiceRuntimeStore
        {
            private const string JournalPath=@"SOFTWARE\WindowsSetupManager\ServiceRuntimeTransactions";
            private static JavaScriptSerializer Serializer(){return new JavaScriptSerializer{MaxJsonLength=65536,RecursionLimit=10};}

            public ServiceRuntimeBackup Load(string name)
            {
                if(!ServiceManager.Optional(name))throw new InvalidOperationException("Unsupported service runtime backup name.");
                using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                using(var journal=root.OpenSubKey(JournalPath)){
                    if(journal==null || !journal.GetValueNames().Contains(name,StringComparer.OrdinalIgnoreCase))return null;
                    if(journal.GetValueKind(name)!=RegistryValueKind.String)throw new InvalidDataException("Invalid service runtime backup type.");
                    var value=(string)journal.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                    var backup=Serializer().Deserialize<ServiceRuntimeBackup>(value);
                    ValidateBackup(backup,name);
                    return backup;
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
