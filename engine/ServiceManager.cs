using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Wsm
{
    public enum ServiceStartupMode { Boot=0, System=1, Automatic=2, Manual=3, Disabled=4 }
    public enum ServiceRestoreIntent { FinalizeOriginal, ReverseVerifiedTarget }

    public sealed class ServiceSnapshot
    {
        public string Name {get;set;}
        public string DisplayName {get;set;}
        public string BinaryPath {get;set;}
        public string Account {get;set;}
        public string LoadGroup {get;set;}
        public string[] Dependencies {get;set;}
        public uint ServiceType {get;set;}
        public uint ErrorControl {get;set;}
        public uint Tag {get;set;}
        public ServiceStartupMode Mode {get;set;}
        public bool Delayed {get;set;}

        internal ServiceSnapshot WithMode(ServiceStartupMode mode)
        {
            var copy=(ServiceSnapshot)MemberwiseClone();
            copy.Mode=mode;
            return copy;
        }
        internal bool Matches(ServiceSnapshot other)
        {
            return other!=null && Name==other.Name && DisplayName==other.DisplayName &&
                BinaryPath==other.BinaryPath && Account==other.Account && LoadGroup==other.LoadGroup &&
                ServiceType==other.ServiceType && ErrorControl==other.ErrorControl && Tag==other.Tag &&
                Mode==other.Mode && Delayed==other.Delayed && Dependencies!=null &&
                other.Dependencies!=null && Dependencies.SequenceEqual(other.Dependencies,StringComparer.Ordinal);
        }
    }

    public sealed class ServiceBackup
    {
        public int Version {get;set;}
        public string Id {get;set;}
        public long? CreatedUtcTicks {get;set;}
        [ScriptIgnore]
        public DateTime? CreatedUtc {get{return ServiceManager.CreationUtc(CreatedUtcTicks);}}
        public ServiceSnapshot Original {get;set;}
        public ServiceStartupMode Target {get;set;}
        public bool VerifiedTarget {get;set;}
        public bool RestorePending {get;set;}

        internal bool Matches(ServiceBackup other)
        {
            return other!=null&&Version==other.Version&&Id==other.Id&&CreatedUtcTicks==other.CreatedUtcTicks&&Target==other.Target&&
                VerifiedTarget==other.VerifiedTarget&&RestorePending==other.RestorePending&&Original.Matches(other.Original);
        }
        internal ServiceBackup WithVerifiedTarget()
        {
            var copy=(ServiceBackup)MemberwiseClone();
            copy.VerifiedTarget=true;
            return copy;
        }
        internal ServiceBackup WithRestorePending()
        {
            var copy=(ServiceBackup)MemberwiseClone();
            copy.RestorePending=true;
            return copy;
        }
        internal string RecoveryStatus(ServiceSnapshot configuration)
        {
            if(Original.Matches(configuration))return "Original";
            if(!Original.WithMode(Target).Matches(configuration))return "Conflict";
            return Version==2&&VerifiedTarget&&!RestorePending?"Changed":"Unverified";
        }
    }

    public sealed class ServiceEntry
    {
        public string Name, DisplayName, State, Error, Description;
        public string[] Dependents;
        public ServiceSnapshot Configuration;
        public ServiceBackup Backup;
        public ServiceRuntimeObservation RuntimeObservation;
        public ServiceRuntimeBackup RuntimeBackup;
        public string RuntimeUnavailable;
        public bool Supported;
        public string RuntimeBackupStatus
        {
            get{return ServiceRuntimeManager.RecoveryStatus(RuntimeBackup,Configuration,RuntimeObservation);}
        }
        public string BackupStatus
        {
            get {
                if(Backup==null)return "";
                return Backup.RecoveryStatus(Configuration);
            }
        }
    }

    internal interface IServiceConfiguration : IDisposable
    {
        ServiceSnapshot Read();
        string Description();
        string[] Dependents();
        void SetMode(ServiceStartupMode mode);
    }

    internal interface IServiceBackend
    {
        IServiceConfiguration Open(string name,bool writable);
    }

    internal interface IServiceBackupStore
    {
        ServiceBackup Load(string name);
        void Save(ServiceBackup backup);
        void VerifyTarget(ServiceBackup backup);
        void BeginRestore(ServiceBackup backup);
        void Remove(ServiceBackup backup);
    }

    public static class ServiceManager
    {
        private static readonly string[] OptionalNames={
            "Fax","MapsBroker","RetailDemo","WMPNetworkSvc",
            "XblAuthManager","XblGameSave","XboxNetApiSvc"
        };

        public static bool Administrator
        {
            get{
                using(var identity=WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        internal static bool Optional(string name)
        {
            return OptionalNames.Contains(name,StringComparer.OrdinalIgnoreCase);
        }
        internal static bool Supported(ServiceSnapshot value)
        {
            return value!=null && Optional(value.Name) &&
                (value.ServiceType==0x10 || value.ServiceType==0x20) &&
                ValidMode(value.Mode) && !String.IsNullOrEmpty(value.BinaryPath) &&
                value.Dependencies!=null;
        }
        internal static bool ValidMode(ServiceStartupMode mode)
        {
            return mode==ServiceStartupMode.Automatic || mode==ServiceStartupMode.Manual || mode==ServiceStartupMode.Disabled;
        }
        internal static bool ValidCreationTicks(long? ticks)
        {
            return !ticks.HasValue||(ticks.Value>=DateTime.MinValue.Ticks&&ticks.Value<=DateTime.MaxValue.Ticks);
        }
        internal static DateTime? CreationUtc(long? ticks)
        {
            return ticks.HasValue&&ValidCreationTicks(ticks)?(DateTime?)new DateTime(ticks.Value,DateTimeKind.Utc):null;
        }
        internal static void ValidateBackup(ServiceBackup backup,string name)
        {
            Guid id;
            if(backup==null || (backup.Version!=1&&backup.Version!=2) || (backup.Version==1&&(backup.VerifiedTarget||backup.RestorePending)) ||
                (backup.RestorePending&&!backup.VerifiedTarget) ||
                !ValidCreationTicks(backup.CreatedUtcTicks) ||
                !Guid.TryParseExact(backup.Id,"N",out id) ||
                id==Guid.Empty || !Supported(backup.Original) ||
                !String.Equals(name,backup.Original.Name,StringComparison.OrdinalIgnoreCase) ||
                !ValidMode(backup.Target) || backup.Target==backup.Original.Mode)
                throw new InvalidDataException("Invalid service backup.");
        }

        public static ServiceEntry[] List(){return List(CancellationToken.None);}

        public static ServiceEntry[] List(CancellationToken cancellation)
        {
            var backend=new NativeServiceBackend();
            var store=new RegistryServiceBackups();
            var runtimeStore=new ServiceRuntimeManager.RegistryRuntimeBackups();
            var entries=new List<ServiceEntry>();
            cancellation.ThrowIfCancellationRequested();
            var controllers=ServiceController.GetServices().Concat(ServiceController.GetDevices()).ToArray();
            try{
                foreach(var controller in controllers){
                    cancellation.ThrowIfCancellationRequested();
                    var entry=new ServiceEntry{Name=controller.ServiceName,DisplayName=controller.DisplayName};
                    try {
                        entry.State=controller.Status.ToString();
                        using(var service=backend.Open(entry.Name,false)){
                            entry.Configuration=service.Read();
                            entry.Description=service.Description();
                            entry.Dependents=service.Dependents();
                        }
                        entry.Supported=Supported(entry.Configuration);
                    } catch(Exception error){entry.Error=error.GetBaseException().Message;entry.Supported=false;}
                    if(Optional(entry.Name)){
                        try {
                            entry.Backup=store.Load(entry.Name);
                            if(entry.Backup!=null)ValidateBackup(entry.Backup,entry.Name);
                        } catch(Exception error){entry.Error=error.GetBaseException().Message;entry.Supported=false;entry.Backup=null;}
                        try{entry.RuntimeBackup=runtimeStore.Load(entry.Name);}
                        catch(Exception error){entry.Error=error.GetBaseException().Message;entry.Supported=false;}
                        if(entry.Configuration!=null){
                            try{
                                using(var runtime=backend.OpenRuntime(entry.Name,false)){
                                    entry.RuntimeObservation=runtime.Observe();
                                    entry.State=entry.RuntimeObservation.State.ToString();
                                    ServiceRuntimeManager.CheckReady(backend,runtime,entry.Configuration,entry.RuntimeObservation,cancellation);
                                }
                            }catch(Exception error){cancellation.ThrowIfCancellationRequested();entry.RuntimeUnavailable=error.GetBaseException().Message;}
                        }
                    }
                    entries.Add(entry);
                }
            }finally{foreach(var controller in controllers)controller.Dispose();}
            foreach(string name in OptionalNames.Where(n=>!entries.Any(e=>String.Equals(e.Name,n,StringComparison.OrdinalIgnoreCase)))){
                cancellation.ThrowIfCancellationRequested();
                var entry=new ServiceEntry{Name=name,DisplayName=name,State="Missing"};
                try {
                    entry.Backup=store.Load(name);
                    if(entry.Backup!=null)entry.DisplayName=entry.Backup.Original.DisplayName;
                }catch(Exception error){entry.Error=error.GetBaseException().Message;}
                try {
                    entry.RuntimeBackup=runtimeStore.Load(name);
                    if(entry.RuntimeBackup!=null)entry.DisplayName=entry.RuntimeBackup.Configuration.DisplayName;
                }catch(Exception error){entry.Error=error.GetBaseException().Message;}
                if(entry.Backup!=null||entry.RuntimeBackup!=null||entry.Error!=null)entries.Add(entry);
            }
            cancellation.ThrowIfCancellationRequested();
            return entries.OrderBy(e=>e.DisplayName,StringComparer.CurrentCultureIgnoreCase).ThenBy(e=>e.Name).ToArray();
        }

        internal static T Locked<T>(Func<T> operation)
        {
            if(!Administrator)throw new UnauthorizedAccessException("Service configuration changes require an elevated administrator session.");
            using(var mutex=new Mutex(false,@"Global\Winquora.ServiceStartup")){
                bool acquired=false;
                try {
                    try{acquired=mutex.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
                    if(!acquired)throw new InvalidOperationException("Another service operation is running.");
                    return operation();
                } finally{if(acquired)mutex.ReleaseMutex();}
            }
        }

        public static string Apply(ServiceSnapshot preview,ServiceStartupMode target,bool en)
        {
            return Locked(()=>{
                ApplyCore(new NativeServiceBackend(),new RegistryServiceBackups(),preview,target,ServiceRuntimeManager.HasBackup);
                return en?"Startup mode changed and verified. The original mode is saved.":"Тип запуска изменён и проверен. Исходное значение сохранено.";
            });
        }
        public static string Restore(ServiceBackup preview,bool en)
        {
            // Legacy callers may finalize an already-original configuration.
            // A reverse write requires explicit approval of the observed target.
            return Restore(preview,preview==null?null:preview.Original,ServiceRestoreIntent.FinalizeOriginal,en);
        }
        public static string Restore(ServiceBackup preview,ServiceSnapshot approvedCurrent,ServiceRestoreIntent intent,bool en)
        {
            return Locked(()=>{
                RestoreCore(new NativeServiceBackend(),new RegistryServiceBackups(),preview,approvedCurrent,intent,ServiceRuntimeManager.HasBackup);
                return en?"Original startup configuration verified and backup finalized.":"Исходный тип запуска проверен. Восстановление завершено.";
            });
        }

        internal static bool HasStartupBackup(string name){return new RegistryServiceBackups().Load(name)!=null;}

        private static void RequireNoRuntimeBackup(Func<string,bool> hasRuntimeBackup,string name)
        {
            if(hasRuntimeBackup!=null&&hasRuntimeBackup(name))
                throw new InvalidOperationException("Restore the service runtime backup before changing its startup mode.");
        }

        internal static void ApplyCore(IServiceBackend backend,IServiceBackupStore store,ServiceSnapshot preview,ServiceStartupMode target,
            Func<string,bool> hasRuntimeBackup=null)
        {
            if(!Supported(preview)||!ValidMode(target)||target==preview.Mode)
                throw new InvalidOperationException("Unsupported service or startup mode.");
            RequireNoRuntimeBackup(hasRuntimeBackup,preview.Name);
            using(var service=backend.Open(preview.Name,true)){
                if(store.Load(preview.Name)!=null)throw new InvalidOperationException("Restore the existing service backup first.");
                CheckCurrent(service,preview,target,true);
                var backup=new ServiceBackup{Version=2,Id=Guid.NewGuid().ToString("N"),CreatedUtcTicks=DateTime.UtcNow.Ticks,
                    Original=preview,Target=target};
                store.Save(backup);
                RequireNoRuntimeBackup(hasRuntimeBackup,preview.Name);
                if(!backup.Matches(store.Load(preview.Name)))
                    throw new IOException("Service backup differs from the saved recovery intent.");
                CheckCurrent(service,preview,target,true);
                service.SetMode(target);
                if(!preview.WithMode(target).Matches(service.Read()))
                    throw new IOException("Service configuration readback differs from the preview. The backup has been retained.");
                store.VerifyTarget(backup);
                if(!backup.WithVerifiedTarget().Matches(store.Load(preview.Name)))
                    throw new IOException("Verified startup configuration could not be read from the recovery journal.");
            }
        }

        internal static void CheckCurrent(IServiceConfiguration service,ServiceSnapshot expected,ServiceStartupMode target,bool requireReversibleDisable=false)
        {
            if(!expected.Matches(service.Read()))throw new InvalidOperationException("Service configuration changed. Refresh and review the backup.");
            if(target==ServiceStartupMode.Disabled||(requireReversibleDisable&&expected.Mode==ServiceStartupMode.Disabled)){
                var dependents=service.Dependents();
                if(!String.IsNullOrEmpty(expected.LoadGroup)||dependents==null||dependents.Length!=0)
                    throw new InvalidOperationException("Dependents or load-order group membership prevent a safe reversible disable operation.");
                if(!expected.Matches(service.Read()))throw new InvalidOperationException("Service configuration changed during dependency verification. Refresh the preview.");
            }
        }

        internal static void RestoreCore(IServiceBackend backend,IServiceBackupStore store,ServiceBackup preview,
            ServiceSnapshot approvedCurrent,ServiceRestoreIntent intent,Func<string,bool> hasRuntimeBackup=null)
        {
            if(preview==null || preview.Original==null)throw new InvalidOperationException("Invalid service backup selection.");
            ValidateBackup(preview,preview.Original.Name);
            string approvedStatus=preview.RecoveryStatus(approvedCurrent);
            if(!((intent==ServiceRestoreIntent.FinalizeOriginal&&approvedStatus=="Original")||
                (intent==ServiceRestoreIntent.ReverseVerifiedTarget&&approvedStatus=="Changed")))
                throw new InvalidOperationException("Service recovery intent or approved configuration is invalid. Refresh the list.");
            RequireNoRuntimeBackup(hasRuntimeBackup,preview.Original.Name);
            var backup=store.Load(preview.Original.Name);
            ValidateBackup(backup,preview.Original.Name);
            if(!backup.Matches(preview))
                throw new InvalidOperationException("Service backup changed. Refresh the list.");
            using(var service=backend.Open(backup.Original.Name,true)){
                var current=service.Read();
                if(!backup.Original.Matches(current)){
                    if(intent!=ServiceRestoreIntent.ReverseVerifiedTarget||backup.RecoveryStatus(current)!="Changed"||
                        !approvedCurrent.Matches(current))
                        throw new InvalidOperationException("Service configuration changed since recovery was approved. Refresh the list.");
                    RequireNoRuntimeBackup(hasRuntimeBackup,backup.Original.Name);
                    if(!backup.Matches(store.Load(backup.Original.Name)))
                        throw new InvalidOperationException("Service backup changed during recovery.");
                    CheckCurrent(service,approvedCurrent,backup.Original.Mode);
                    store.BeginRestore(backup);
                    backup=backup.WithRestorePending();
                    RequireNoRuntimeBackup(hasRuntimeBackup,backup.Original.Name);
                    if(!backup.Matches(store.Load(backup.Original.Name)))
                        throw new IOException("Service startup reverse intent could not be verified.");
                    CheckCurrent(service,approvedCurrent,backup.Original.Mode);
                    service.SetMode(backup.Original.Mode);
                }
                if(!backup.Matches(store.Load(backup.Original.Name)))
                    throw new InvalidOperationException("Service backup changed during recovery.");
                if(!backup.Original.Matches(service.Read()))
                    throw new IOException("Original service configuration could not be verified.");
                store.Remove(backup);
                if(store.Load(backup.Original.Name)!=null)
                    throw new IOException("Service recovery journal could not be finalized.");
            }
        }

        internal sealed class RegistryServiceBackups : IServiceBackupStore
        {
            private const string JournalPath=@"SOFTWARE\WindowsSetupManager\ServiceTransactions";
            private static JavaScriptSerializer Serializer(){return new JavaScriptSerializer{MaxJsonLength=65536,RecursionLimit=8};}
            internal static ServiceBackup Decode(string value,string name)
            {
                if(String.IsNullOrEmpty(value)||value.Length>65536)throw new InvalidDataException("Invalid service backup size.");
                var serializer=Serializer();
                ServiceBackup backup;
                try{backup=serializer.Deserialize<ServiceBackup>(value);}
                catch(ArgumentException error){throw new InvalidDataException("Invalid service backup JSON.",error);}
                catch(InvalidOperationException error){throw new InvalidDataException("Invalid service backup JSON.",error);}
                ValidateBackup(backup,name);
                bool canonical=StrictJournalJson.Equivalent(value,serializer.Serialize(backup));
                if(!canonical&&!backup.CreatedUtcTicks.HasValue){
                    // Exact historical field sets and types; reflection can change member order.
                    canonical=StrictJournalJson.Equivalent(value,serializer.Serialize(new {backup.Version,backup.Id,backup.Original,backup.Target,
                        backup.VerifiedTarget,backup.RestorePending}));
                    if(!canonical&&backup.Version==1)
                        canonical=StrictJournalJson.Equivalent(value,serializer.Serialize(new {backup.Version,backup.Id,backup.Original,backup.Target}));
                }
                if(!canonical)throw new InvalidDataException("Noncanonical service backup JSON.");
                return backup;
            }
            public ServiceBackup Load(string name)
            {
                if(!Optional(name))throw new InvalidOperationException("Unsupported backup name.");
                using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                using(var journal=root.OpenSubKey(JournalPath)){
                    if(journal==null || !journal.GetValueNames().Contains(name,StringComparer.OrdinalIgnoreCase))return null;
                    if(journal.GetValueKind(name)!=RegistryValueKind.String)throw new InvalidDataException("Invalid service backup type.");
                    var value=(string)journal.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                    return Decode(value,name);
                }
            }
            public void Save(ServiceBackup backup)
            {
                Write(null,backup);
            }
            public void VerifyTarget(ServiceBackup backup)
            {
                if(backup.Version!=2||backup.VerifiedTarget)throw new InvalidOperationException("Invalid target verification record.");
                Write(backup,backup.WithVerifiedTarget());
            }
            public void BeginRestore(ServiceBackup backup)
            {
                if(backup.Version!=2||!backup.VerifiedTarget||backup.RestorePending)
                    throw new InvalidOperationException("Invalid startup reverse intent.");
                Write(backup,backup.WithRestorePending());
            }
            private void Write(ServiceBackup expected,ServiceBackup backup)
            {
                string name=backup.Original.Name;
                ValidateBackup(backup,name);
                using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                using(var journal=root.CreateSubKey(JournalPath)){
                    var current=Load(name);
                    if(expected==null?current!=null:!expected.Matches(current))
                        throw new InvalidOperationException("Service backup changed.");
                    journal.SetValue(name,Serializer().Serialize(backup),RegistryValueKind.String);
                    Flush(journal);
                }
                if(!backup.Matches(Load(name)))
                    throw new IOException("Service backup readback failed.");
            }
            public void Remove(ServiceBackup backup)
            {
                using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                using(var journal=root.OpenSubKey(JournalPath,true)){
                    var current=Load(backup.Original.Name);
                    if(!backup.Matches(current))
                        throw new InvalidOperationException("Service backup changed.");
                    journal.DeleteValue(backup.Original.Name,true);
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

    internal sealed class NativeServiceBackend : IServiceBackend,IServiceRuntimeBackend
    {
        public IServiceConfiguration Open(string name,bool writable)
        {
            if(writable && !ServiceManager.Optional(name))throw new InvalidOperationException("Unsupported service name.");
            return new NativeServiceConfiguration(name,writable,false,false);
        }

        public IServiceRuntimeSession OpenRuntime(string name,bool writable)
        {
            if(writable&&!ServiceManager.Optional(name))throw new InvalidOperationException("Unsupported runtime service name.");
            return new NativeServiceConfiguration(name,false,true,writable);
        }

        private sealed class NativeServiceConfiguration : IServiceConfiguration,IServiceRuntimeSession
        {
            private IntPtr handle, dependentHandle;
            private readonly string name;
            private readonly bool writable,runtimeWritable;

            internal NativeServiceConfiguration(string name,bool writable,bool runtimeAccess,bool runtimeWritable)
            {
                this.name=name;
                this.writable=writable;
                this.runtimeWritable=runtimeWritable;
                IntPtr manager=OpenSCManager(null,null,0x1);
                if(manager==IntPtr.Zero)throw LastError();
                try{
                    // Query config; configuration writes need change config and
                    // dependent enumeration. Runtime writes need status, start,
                    // stop and dependent enumeration, with no change-config access.
                    uint access=0x1u|(writable?0x2u|0x8u:0)|(runtimeAccess?0x4u:0)|(runtimeWritable?0x8u|0x10u|0x20u:0);
                    handle=OpenService(manager,name,access);
                    if(handle==IntPtr.Zero)throw LastError();
                    if(!writable&&!runtimeWritable)dependentHandle=OpenService(manager,name,0x8u);
                } finally{CloseServiceHandle(manager);}
            }

            public ServiceSnapshot Read()
            {
                uint required;
                if(QueryServiceConfig(handle,IntPtr.Zero,0,out required) || Marshal.GetLastWin32Error()!=122 || required==0 || required>8192)
                    throw new IOException("Service configuration size query failed.");
                IntPtr buffer=Marshal.AllocHGlobal((int)required);
                try{
                    if(!QueryServiceConfig(handle,buffer,required,out required))throw LastError();
                    var value=(QueryConfig)Marshal.PtrToStructure(buffer,typeof(QueryConfig));
                    int delayed=(value.Type&0x30)!=0?ReadDelayed():0;
                    return new ServiceSnapshot{
                        Name=name,DisplayName=ReadString(value.DisplayName),BinaryPath=ReadString(value.BinaryPath),
                        LoadGroup=ReadString(value.LoadGroup),Account=ReadString(value.Account),Dependencies=ReadMultiString(value.Dependencies),
                        ServiceType=value.Type,Mode=(ServiceStartupMode)value.StartType,ErrorControl=value.ErrorControl,Tag=value.Tag,
                        Delayed=delayed!=0
                    };
                } finally{Marshal.FreeHGlobal(buffer);}
            }
            private int ReadDelayed()
            {
                IntPtr buffer=Marshal.AllocHGlobal(4);
                try{
                    uint needed;
                    if(!QueryServiceConfig2(handle,3,buffer,4,out needed))throw LastError();
                    return Marshal.ReadInt32(buffer);
                }finally{Marshal.FreeHGlobal(buffer);}
            }
            public string Description()
            {
                uint needed;
                if(QueryServiceConfig2(handle,1,IntPtr.Zero,0,out needed) ||
                    Marshal.GetLastWin32Error()!=122 || needed==0 || needed>8192)return null;
                IntPtr buffer=Marshal.AllocHGlobal((int)needed);
                try{
                    if(!QueryServiceConfig2(handle,1,buffer,needed,out needed))return null;
                    string description=ReadString(Marshal.ReadIntPtr(buffer));
                    return description;
                }finally{Marshal.FreeHGlobal(buffer);}
            }
            public string[] Dependents()
            {
                IntPtr queryHandle=writable||runtimeWritable?handle:dependentHandle;
                if(queryHandle==IntPtr.Zero)throw new UnauthorizedAccessException("Service dependent information is unavailable.");
                uint required,count;
                if(EnumDependentServices(queryHandle,3,IntPtr.Zero,0,out required,out count))return new string[0];
                if(Marshal.GetLastWin32Error()!=234 || required==0 || required>1024*1024)throw LastError();
                IntPtr buffer=Marshal.AllocHGlobal((int)required);
                try{
                    if(!EnumDependentServices(queryHandle,3,buffer,required,out required,out count))throw LastError();
                    int size=Marshal.SizeOf(typeof(EnumStatus));
                    var names=new List<string>();
                    for(int i=0;i<count;i++){
                        var status=(EnumStatus)Marshal.PtrToStructure(IntPtr.Add(buffer,i*size),typeof(EnumStatus));
                        names.Add(ReadString(status.Name));
                    }
                    return names.OrderBy(n=>n,StringComparer.OrdinalIgnoreCase).ToArray();
                }finally{Marshal.FreeHGlobal(buffer);}
            }
            public void SetMode(ServiceStartupMode mode)
            {
                if(!writable || !ServiceManager.Optional(name) || !ServiceManager.ValidMode(mode))
                    throw new InvalidOperationException("Unsupported SCM operation.");
                if(!ChangeServiceConfig(handle,0xffffffff,(uint)mode,0xffffffff,null,null,IntPtr.Zero,null,null,null,null))
                    throw LastError();
            }
            public ServiceRuntimeObservation Observe()
            {
                StatusProcess status;
                uint needed;
                if(!QueryServiceStatusEx(handle,0,out status,(uint)Marshal.SizeOf(typeof(StatusProcess)),out needed))
                    throw LastError();
                var state=(ServiceRuntimeState)status.State;
                uint processId=state==ServiceRuntimeState.Running?status.ProcessId:0;
                long creation=processId==0?0:ReadProcessCreation(processId);
                return new ServiceRuntimeObservation{
                    State=state,CanStop=(status.Controls&0x1u)!=0,ProcessId=processId,ProcessCreationFileTime=creation,
                    Win32ExitCode=status.Win32Exit,ServiceExitCode=status.ServiceExit
                };
            }
            public void Transition(ServiceRuntimeState target)
            {
                if(!runtimeWritable || !ServiceManager.Optional(name) || !ServiceRuntimeManager.Stable(target))
                    throw new InvalidOperationException("Unsupported service runtime operation.");
                if(target==ServiceRuntimeState.Running){
                    if(!StartService(handle,0,IntPtr.Zero))throw LastError();
                }else{
                    Status status;
                    // Send STOP to the individual selected service. Windows
                    // refuses the request when another dependent service is running.
                    if(!ControlService(handle,1,out status))throw LastError();
                }
            }
            public void Dispose()
            {
                if(dependentHandle!=IntPtr.Zero){CloseServiceHandle(dependentHandle);dependentHandle=IntPtr.Zero;}
                if(handle!=IntPtr.Zero){CloseServiceHandle(handle);handle=IntPtr.Zero;}
            }
        }

        private static Win32Exception LastError(){return new Win32Exception(Marshal.GetLastWin32Error());}
        private static long ReadProcessCreation(uint processId)
        {
            IntPtr process=OpenProcess(0x1000,false,processId); // PROCESS_QUERY_LIMITED_INFORMATION
            if(process==IntPtr.Zero)return 0;
            try{
                long creation,exit,kernel,user;
                return GetProcessTimes(process,out creation,out exit,out kernel,out user)?creation:0;
            }finally{CloseHandle(process);}
        }
        private static string ReadString(IntPtr pointer){return pointer==IntPtr.Zero?"":Marshal.PtrToStringUni(pointer);}
        private static string[] ReadMultiString(IntPtr pointer)
        {
            var list=new List<string>();
            while(pointer!=IntPtr.Zero){
                string value=ReadString(pointer);
                if(value.Length==0)break;
                list.Add(value);
                pointer=IntPtr.Add(pointer,(value.Length+1)*2);
            }
            return list.ToArray();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct QueryConfig
        {
            public uint Type,StartType,ErrorControl;
            public IntPtr BinaryPath,LoadGroup;
            public uint Tag;
            public IntPtr Dependencies,Account,DisplayName;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct EnumStatus
        {
            public IntPtr Name,DisplayName;
            public uint Type,State,Controls,Win32Exit,ServiceExit,Checkpoint,WaitHint;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Status
        {
            public uint Type,State,Controls,Win32Exit,ServiceExit,Checkpoint,WaitHint;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct StatusProcess
        {
            public uint Type,State,Controls,Win32Exit,ServiceExit,Checkpoint,WaitHint,ProcessId,Flags;
        }

        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr OpenSCManager(string machine,string database,uint access);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern IntPtr OpenService(IntPtr manager,string name,uint access);
        [DllImport("advapi32.dll",SetLastError=true)]
        private static extern bool CloseServiceHandle(IntPtr handle);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool QueryServiceConfig(IntPtr service,IntPtr buffer,uint bytes,out uint needed);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool QueryServiceConfig2(IntPtr service,uint level,IntPtr buffer,uint bytes,out uint needed);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool EnumDependentServices(IntPtr service,uint state,IntPtr buffer,uint bytes,out uint needed,out uint count);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool ChangeServiceConfig(IntPtr service,uint type,uint start,uint error,string path,string group,IntPtr tag,string dependencies,string account,string password,string display);
        [DllImport("advapi32.dll",SetLastError=true)]
        private static extern bool QueryServiceStatusEx(IntPtr service,uint level,out StatusProcess status,uint bytes,out uint needed);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,EntryPoint="StartServiceW")]
        private static extern bool StartService(IntPtr service,uint count,IntPtr arguments);
        [DllImport("advapi32.dll",SetLastError=true)]
        private static extern bool ControlService(IntPtr service,uint code,out Status status);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern IntPtr OpenProcess(uint access,bool inherit,uint processId);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool GetProcessTimes(IntPtr process,out long creation,out long exit,out long kernel,out long user);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
