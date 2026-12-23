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
        public ServiceSnapshot Original {get;set;}
        public ServiceStartupMode Target {get;set;}
    }

    public sealed class ServiceEntry
    {
        public string Name, DisplayName, State, Error, Description;
        public string[] Dependents;
        public ServiceSnapshot Configuration;
        public ServiceBackup Backup;
        public bool Supported;
        public string BackupStatus
        {
            get {
                if(Backup==null)return "";
                if(Backup.Original.Matches(Configuration))return "Original";
                if(Backup.Original.WithMode(Backup.Target).Matches(Configuration))return "Changed";
                return "Conflict";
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
        private static void ValidateBackup(ServiceBackup backup,string name)
        {
            Guid id;
            if(backup==null || backup.Version!=1 || !Guid.TryParseExact(backup.Id,"N",out id) ||
                id==Guid.Empty || !Supported(backup.Original) ||
                !String.Equals(name,backup.Original.Name,StringComparison.OrdinalIgnoreCase) ||
                !ValidMode(backup.Target) || backup.Target==backup.Original.Mode)
                throw new InvalidDataException("Invalid service backup.");
        }

        public static ServiceEntry[] List()
        {
            var backend=new NativeServiceBackend();
            var store=new RegistryServiceBackups();
            var entries=new List<ServiceEntry>();
            foreach(var controller in ServiceController.GetServices().Concat(ServiceController.GetDevices())){
                using(controller){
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
                    }
                    entries.Add(entry);
                }
            }
            foreach(string name in OptionalNames.Where(n=>!entries.Any(e=>String.Equals(e.Name,n,StringComparison.OrdinalIgnoreCase)))){
                try {
                    var backup=store.Load(name);
                    if(backup!=null){
                        ValidateBackup(backup,name);
                        entries.Add(new ServiceEntry{Name=name,DisplayName=backup.Original.DisplayName,State="Missing",Backup=backup});
                    }
                } catch(Exception error){entries.Add(new ServiceEntry{Name=name,DisplayName=name,State="Missing",Error=error.GetBaseException().Message});}
            }
            return entries.OrderBy(e=>e.DisplayName,StringComparer.CurrentCultureIgnoreCase).ThenBy(e=>e.Name).ToArray();
        }

        private static T Locked<T>(Func<T> operation)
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
                ApplyCore(new NativeServiceBackend(),new RegistryServiceBackups(),preview,target);
                return en?"Startup mode changed and verified. The original mode is saved.":"Тип запуска изменён и проверен. Исходное значение сохранено.";
            });
        }
        public static string Restore(ServiceBackup preview,bool en)
        {
            return Locked(()=>{
                RestoreCore(new NativeServiceBackend(),new RegistryServiceBackups(),preview);
                return en?"Original startup configuration verified and backup finalized.":"Исходный тип запуска проверен. Восстановление завершено.";
            });
        }

        internal static void ApplyCore(IServiceBackend backend,IServiceBackupStore store,ServiceSnapshot preview,ServiceStartupMode target)
        {
            if(!Supported(preview)||!ValidMode(target)||target==preview.Mode)
                throw new InvalidOperationException("Unsupported service or startup mode.");
            using(var service=backend.Open(preview.Name,true)){
                if(store.Load(preview.Name)!=null)throw new InvalidOperationException("Restore the existing service backup first.");
                CheckCurrent(service,preview,target,true);
                var backup=new ServiceBackup{Version=1,Id=Guid.NewGuid().ToString("N"),Original=preview,Target=target};
                store.Save(backup);
                CheckCurrent(service,preview,target,true);
                service.SetMode(target);
                if(!preview.WithMode(target).Matches(service.Read()))
                    throw new IOException("Service configuration readback differs from the preview. The backup has been retained.");
            }
        }

        private static void CheckCurrent(IServiceConfiguration service,ServiceSnapshot expected,ServiceStartupMode target,bool requireReversibleDisable=false)
        {
            if(!expected.Matches(service.Read()))throw new InvalidOperationException("Service configuration changed. Refresh and review the backup.");
            if((target==ServiceStartupMode.Disabled||(requireReversibleDisable&&expected.Mode==ServiceStartupMode.Disabled)) &&
                (!String.IsNullOrEmpty(expected.LoadGroup)||service.Dependents().Length!=0))
                throw new InvalidOperationException("Dependents or load-order group membership prevent a safe reversible disable operation.");
        }

        internal static void RestoreCore(IServiceBackend backend,IServiceBackupStore store,ServiceBackup preview)
        {
            if(preview==null || preview.Original==null)throw new InvalidOperationException("Invalid service backup selection.");
            ValidateBackup(preview,preview.Original.Name);
            var backup=store.Load(preview.Original.Name);
            ValidateBackup(backup,preview.Original.Name);
            if(backup.Id!=preview.Id || backup.Target!=preview.Target || !backup.Original.Matches(preview.Original))
                throw new InvalidOperationException("Service backup changed. Refresh the list.");
            using(var service=backend.Open(backup.Original.Name,true)){
                var current=service.Read();
                if(!backup.Original.Matches(current)){
                    var expected=backup.Original.WithMode(backup.Target);
                    CheckCurrent(service,expected,backup.Original.Mode);
                    service.SetMode(backup.Original.Mode);
                }
                if(!backup.Original.Matches(service.Read()))
                    throw new IOException("Original service configuration could not be verified.");
                store.Remove(backup);
            }
        }

        private sealed class RegistryServiceBackups : IServiceBackupStore
        {
            private const string JournalPath=@"SOFTWARE\WindowsSetupManager\ServiceTransactions";
            private static JavaScriptSerializer Serializer(){return new JavaScriptSerializer{MaxJsonLength=65536,RecursionLimit=8};}
            public ServiceBackup Load(string name)
            {
                if(!Optional(name))throw new InvalidOperationException("Unsupported backup name.");
                using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                using(var journal=root.OpenSubKey(JournalPath)){
                    if(journal==null || !journal.GetValueNames().Contains(name,StringComparer.OrdinalIgnoreCase))return null;
                    if(journal.GetValueKind(name)!=RegistryValueKind.String)throw new InvalidDataException("Invalid service backup type.");
                    var value=(string)journal.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                    var backup=Serializer().Deserialize<ServiceBackup>(value);
                    ValidateBackup(backup,name);
                    return backup;
                }
            }
            public void Save(ServiceBackup backup)
            {
                ValidateBackup(backup,backup.Original.Name);
                using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                using(var journal=root.CreateSubKey(JournalPath)){
                    if(Load(backup.Original.Name)!=null)throw new InvalidOperationException("Service backup already exists.");
                    journal.SetValue(backup.Original.Name,Serializer().Serialize(backup),RegistryValueKind.String);
                    Flush(journal);
                }
                var readback=Load(backup.Original.Name);
                if(readback==null || readback.Id!=backup.Id || readback.Target!=backup.Target || !readback.Original.Matches(backup.Original))
                    throw new IOException("Service backup readback failed.");
            }
            public void Remove(ServiceBackup backup)
            {
                using(var root=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
                using(var journal=root.OpenSubKey(JournalPath,true)){
                    var current=Load(backup.Original.Name);
                    if(current==null || current.Id!=backup.Id || current.Target!=backup.Target || !current.Original.Matches(backup.Original))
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

    internal sealed class NativeServiceBackend : IServiceBackend
    {
        public IServiceConfiguration Open(string name,bool writable)
        {
            if(writable && !ServiceManager.Optional(name))throw new InvalidOperationException("Unsupported service name.");
            return new NativeServiceConfiguration(name,writable);
        }

        private sealed class NativeServiceConfiguration : IServiceConfiguration
        {
            private IntPtr handle, dependentHandle;
            private readonly string name;
            private readonly bool writable;

            internal NativeServiceConfiguration(string name,bool writable)
            {
                this.name=name;
                this.writable=writable;
                IntPtr manager=OpenSCManager(null,null,0x1);
                if(manager==IntPtr.Zero)throw LastError();
                try{
                    handle=OpenService(manager,name,0x1u|(writable?0x2u|0x8u:0));
                    if(handle==IntPtr.Zero)throw LastError();
                    if(!writable)dependentHandle=OpenService(manager,name,0x8u);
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
                IntPtr queryHandle=writable?handle:dependentHandle;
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
            public void Dispose()
            {
                if(dependentHandle!=IntPtr.Zero){CloseServiceHandle(dependentHandle);dependentHandle=IntPtr.Zero;}
                if(handle!=IntPtr.Zero){CloseServiceHandle(handle);handle=IntPtr.Zero;}
            }
        }

        private static Win32Exception LastError(){return new Win32Exception(Marshal.GetLastWin32Error());}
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
    }
}
