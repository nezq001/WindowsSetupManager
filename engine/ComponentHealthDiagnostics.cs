using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Wsm
{
    public enum ComponentHealthMode { FlagsOnly, FullScan }
    public enum ComponentHealthState { Healthy=0, Repairable=1, NonRepairable=2 }
    public enum ComponentHealthStatus { Completed, Cancelled, Failed, Unavailable, AdministratorRequired, Busy, InvalidHealthState, CleanupFailed }
    public enum ComponentHealthStage { NotStarted, LoadLibrary, Initialize, OpenSession, Check, CloseSession, Shutdown, Complete }
    public sealed class ComponentHealthProgress
    {
        public uint Current {get;internal set;}
        public uint Total {get;internal set;}
        public double Percent {get{return Total==0?0:100.0*Current/Total;}}
    }
    public sealed class ComponentHealthResult
    {
        public ComponentHealthMode Mode {get;internal set;}
        public ComponentHealthStatus Status {get;internal set;}
        public ComponentHealthStage Stage {get;internal set;}
        public ComponentHealthState? Health {get;internal set;}
        public int? InitializeHResult {get;internal set;}
        public int? OpenHResult {get;internal set;}
        public int? CheckHResult {get;internal set;}
        public int? CloseHResult {get;internal set;}
        public int? ShutdownHResult {get;internal set;}
        public bool CancellationRequested {get;internal set;}
        public DateTime ObservedUtc {get;internal set;}
        public TimeSpan Elapsed {get;internal set;}
        public string Detail {get;internal set;}
    }
    internal interface IComponentHealthApi : IDisposable
    {
        int Initialize();
        int Open(out uint session);
        int Check(uint session,bool scan,CancellationToken cancellation,Action<uint,uint> progress,out int health);
        int Close(uint session);
        int Shutdown();
    }
    public static class ComponentHealthDiagnostics
    {
        private static int active;
        public static bool Administrator
        {
            get{
                using(var identity=WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }
        public static ComponentHealthResult Read(ComponentHealthMode mode,CancellationToken cancellation,Action<ComponentHealthProgress> progress=null)
        {
            return ReadCore(mode,()=>Administrator,()=>new NativeComponentHealthApi(),cancellation,progress);
        }
        internal static ComponentHealthResult ReadCore(ComponentHealthMode mode,Func<bool> administrator,Func<IComponentHealthApi> factory,
            CancellationToken cancellation,Action<ComponentHealthProgress> progress)
        {
            if(mode!=ComponentHealthMode.FlagsOnly&&mode!=ComponentHealthMode.FullScan)throw new ArgumentException("Unknown component health mode.");
            var watch=Stopwatch.StartNew();
            var result=new ComponentHealthResult{Mode=mode,Stage=ComponentHealthStage.NotStarted,Status=ComponentHealthStatus.Unavailable};
            IComponentHealthApi api=null;
            bool entered=false,initialized=false,opened=false;
            uint session=0;
            try{
                cancellation.ThrowIfCancellationRequested();
                if(!administrator()){result.Status=ComponentHealthStatus.AdministratorRequired;return result;}
                cancellation.ThrowIfCancellationRequested();
                if(Interlocked.CompareExchange(ref active,1,0)!=0){result.Status=ComponentHealthStatus.Busy;return result;}
                entered=true;
                result.Stage=ComponentHealthStage.LoadLibrary;
                api=factory();
                cancellation.ThrowIfCancellationRequested();
                result.Stage=ComponentHealthStage.Initialize;
                result.InitializeHResult=api.Initialize();
                if(result.InitializeHResult!=0){result.Status=ComponentHealthStatus.Failed;return result;}
                initialized=true;
                cancellation.ThrowIfCancellationRequested();
                result.Stage=ComponentHealthStage.OpenSession;
                result.OpenHResult=api.Open(out session);
                if(result.OpenHResult!=0){result.Status=ComponentHealthStatus.Failed;return result;}
                opened=true;
                cancellation.ThrowIfCancellationRequested();
                result.Stage=ComponentHealthStage.Check;
                int health;
                result.CheckHResult=api.Check(session,mode==ComponentHealthMode.FullScan,cancellation,
                    (current,total)=>PublishProgress(current,total,progress),out health);
                if(result.CheckHResult==0){
                    if(health>=0&&health<=2){result.Health=(ComponentHealthState)health;result.Status=ComponentHealthStatus.Completed;}
                    else result.Status=ComponentHealthStatus.InvalidHealthState;
                }else if(IsCancellationHResult(result.CheckHResult.Value))result.Status=ComponentHealthStatus.Cancelled;
                else result.Status=ComponentHealthStatus.Failed;
            }catch(OperationCanceledException){result.Status=ComponentHealthStatus.Cancelled;}
            catch(Exception error){
                result.Status=result.Stage==ComponentHealthStage.LoadLibrary||result.Stage==ComponentHealthStage.NotStarted?
                    ComponentHealthStatus.Unavailable:ComponentHealthStatus.Failed;
                result.Detail=Bound(error);
            }finally{
                bool cleanupFailed=false;
                if(opened){
                    try{result.CloseHResult=api.Close(session);if(result.CloseHResult!=0)cleanupFailed=true;}
                    catch(Exception error){cleanupFailed=true;AppendError(result,"CloseSession",error);}
                    if(cleanupFailed&&result.Status==ComponentHealthStatus.Completed)result.Stage=ComponentHealthStage.CloseSession;
                }
                if(initialized){
                    bool failed=false;
                    try{result.ShutdownHResult=api.Shutdown();failed=result.ShutdownHResult!=0;}
                    catch(Exception error){failed=true;AppendError(result,"Shutdown",error);}
                    if(failed&&result.Status==ComponentHealthStatus.Completed&&result.Stage!=ComponentHealthStage.CloseSession)
                        result.Stage=ComponentHealthStage.Shutdown;
                    cleanupFailed|=failed;
                }
                if(api!=null){
                    try{api.Dispose();}catch(Exception error){cleanupFailed=true;AppendError(result,"Dispose",error);}
                }
                if(result.Status==ComponentHealthStatus.Completed){
                    if(cleanupFailed)result.Status=ComponentHealthStatus.CleanupFailed;
                    else result.Stage=ComponentHealthStage.Complete;
                }
                if(entered)Interlocked.Exchange(ref active,0);
                result.CancellationRequested=cancellation.IsCancellationRequested;
                result.ObservedUtc=DateTime.UtcNow;result.Elapsed=watch.Elapsed;
            }
            return result;
        }
        internal static bool IsCancellationHResult(int value)
        {
            return value==unchecked((int)0x800704C7)||value==unchecked((int)0x800703E3);
        }
        private static void PublishProgress(uint current,uint total,Action<ComponentHealthProgress> progress)
        {
            if(progress==null||total==0||current>total)return;
            try{progress(new ComponentHealthProgress{Current=current,Total=total});}
            catch(Exception){/* Client reporting must never escape a DISM callback. */}
        }
        private static string Bound(Exception error)
        {
            string message=error.GetBaseException().Message??error.GetType().Name;
            return message.Length>512?message.Substring(0,512):message;
        }
        private static void AppendError(ComponentHealthResult result,string stage,Exception error)
        {
            result.Detail=(String.IsNullOrEmpty(result.Detail)?"":result.Detail+Environment.NewLine)+stage+": "+Bound(error);
        }
        private static string T(bool en,string ru,string english){return en?english:ru;}
        private static void AddHResult(StringBuilder text,string stage,int? value)
        {
            if(value.HasValue)text.AppendLine(stage+" HRESULT 0x"+unchecked((uint)value.Value).ToString("X8",CultureInfo.InvariantCulture));
        }
        public static string Report(ComponentHealthResult result,bool en)
        {
            if(result==null)throw new ArgumentNullException("result");
            var text=new StringBuilder();
            text.AppendLine(T(en,"Состояние хранилища компонентов Windows","Windows component store health"));
            text.AppendLine(result.Mode==ComponentHealthMode.FlagsOnly?
                T(en,"Проверка сохранённых флагов повреждения","Check recorded corruption flags"):
                T(en,"Полное сканирование хранилища компонентов","Full component store scan"));
            text.AppendLine(T(en,"Наблюдение (UTC) ","Observed (UTC) ")+result.ObservedUtc.ToString("u",CultureInfo.InvariantCulture));
            text.AppendLine(T(en,"Состояние операции: ","Operation status: ")+result.Status+" · "+result.Stage);
            if(result.Health.HasValue){
                if(result.Health.Value==ComponentHealthState.Healthy)text.AppendLine(result.Mode==ComponentHealthMode.FlagsOnly?
                    T(en,"DISM не сообщает о сохранённом признаке повреждения.","DISM reports no recorded corruption flag."):
                    T(en,"DISM сообщает: повреждений не обнаружено.","DISM reports no corruption."));
                else if(result.Health.Value==ComponentHealthState.Repairable)text.AppendLine(T(en,"DISM сообщает об устранимом повреждении.","DISM reports repairable corruption."));
                else text.AppendLine(T(en,"DISM сообщает о неустранимом повреждении.","DISM reports non-repairable corruption."));
            }else text.AppendLine(T(en,"Подтверждённое состояние хранилища недоступно.","Confirmed component store health unavailable."));
            if(result.CancellationRequested)text.AppendLine(result.Status==ComponentHealthStatus.Completed||result.Status==ComponentHealthStatus.CleanupFailed?
                T(en,"Отмена запрошена; DISM завершил проверку и вернул результат.","Cancellation requested; DISM completed the check and returned a result."):
                T(en,"Отмена запрошена; проверьте состояние после завершения Windows.","Cancellation requested; verify health after Windows finishes."));
            if(result.Status==ComponentHealthStatus.AdministratorRequired)text.AppendLine(T(en,"Требуется повышенная сессия администратора.","An elevated administrator session is required."));
            AddHResult(text,"DismInitialize",result.InitializeHResult);AddHResult(text,"DismOpenSession",result.OpenHResult);
            AddHResult(text,"DismCheckImageHealth",result.CheckHResult);AddHResult(text,"DismCloseSession",result.CloseHResult);AddHResult(text,"DismShutdown",result.ShutdownHResult);
            if(!String.IsNullOrEmpty(result.Detail))text.AppendLine(result.Detail);
            text.AppendLine(T(en,"DISM записывает диагностические журналы; полное сканирование может обновить флаги состояния. Операция восстановления не вызывается.",
                "DISM writes diagnostic logs; a full scan can update health flags. No repair operation is invoked."));
            return text.ToString();
        }
    }

    internal sealed class NativeComponentHealthApi : IComponentHealthApi
    {
        internal const string OnlineImage="DISM_{53BFAE52-B167-4E2F-A258-0A37B57FF845}";
        private static int lifecycleUncertain;
        private IntPtr module;
        private bool unsafeToUnload;
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int InitializeNative(int level,string log,string scratch);
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int OpenNative(string path,string windows,string drive,out uint session);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate void ProgressNative(uint current,uint total,IntPtr context);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int CheckNative(uint session,[MarshalAs(UnmanagedType.Bool)] bool scan,IntPtr cancel,ProgressNative progress,IntPtr context,out int health);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int CloseNative(uint session);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int ShutdownNative();
        private readonly InitializeNative initialize;
        private readonly OpenNative open;
        private readonly CheckNative check;
        private readonly CloseNative close;
        private readonly ShutdownNative shutdown;
        internal NativeComponentHealthApi()
        {
            if(Thread.VolatileRead(ref lifecycleUncertain)!=0)throw new InvalidOperationException("A previous DISM session did not shut down cleanly; restart the application.");
            string system=Environment.SystemDirectory;
            string expected=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32");
            if(!Path.IsPathRooted(system)||!String.Equals(system,expected,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("System DISM path unavailable.");
            string path=Path.Combine(system,"DismApi.dll");
            if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw new FileNotFoundException("System DISM library unavailable.");
            module=LoadLibraryExW(path,IntPtr.Zero,0x100|0x800);
            if(module==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
            try{
                var actual=new StringBuilder(32768);
                uint length=GetModuleFileNameW(module,actual,actual.Capacity);
                if(length==0||length>=actual.Capacity||!String.Equals(Path.GetFullPath(actual.ToString()),Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Loaded DISM library path did not match the Windows system directory.");
                initialize=Resolve<InitializeNative>("DismInitialize");
                open=Resolve<OpenNative>("DismOpenSession");
                check=Resolve<CheckNative>("DismCheckImageHealth");
                close=Resolve<CloseNative>("DismCloseSession");
                shutdown=Resolve<ShutdownNative>("DismShutdown");
            }catch{Dispose();throw;}
        }
        private T Resolve<T>(string name) where T:class
        {
            IntPtr address=GetProcAddress(module,name);
            if(address==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address,typeof(T));
        }
        public int Initialize()
        {
            unsafeToUnload=true;
            int code=initialize(1,null,null); // DismLogErrorsWarnings
            if(code!=0)unsafeToUnload=false;
            return code;
        }
        public int Open(out uint session){return open(OnlineImage,null,null,out session);}
        public int Check(uint session,bool scan,CancellationToken cancellation,Action<uint,uint> progress,out int health)
        {
            cancellation.ThrowIfCancellationRequested();
            using(var stop=new ManualResetEvent(false))
            using(cancellation.Register(()=>stop.Set())){
                ProgressNative callback=(current,total,context)=>{try{progress(current,total);}catch(Exception){}};
                int code=check(session,scan,stop.SafeWaitHandle.DangerousGetHandle(),callback,IntPtr.Zero,out health);
                GC.KeepAlive(callback);
                return code;
            }
        }
        public int Close(uint session){return close(session);}
        public int Shutdown()
        {
            int code=shutdown();
            if(code==0)unsafeToUnload=false;
            return code;
        }
        public void Dispose()
        {
            if(module==IntPtr.Zero)return;
            if(unsafeToUnload){
                // DISM may still own native resources after failed shutdown.
                // Keep this library reference until process exit and refuse a new session.
                Interlocked.Exchange(ref lifecycleUncertain,1);
            }else FreeLibrary(module);
            module=IntPtr.Zero;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        private static extern IntPtr LoadLibraryExW(string path,IntPtr file,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        private static extern uint GetModuleFileNameW(IntPtr module,StringBuilder path,int size);
        [DllImport("kernel32.dll",CharSet=CharSet.Ansi,SetLastError=true,ExactSpelling=true)]
        private static extern IntPtr GetProcAddress(IntPtr module,string name);
        [DllImport("kernel32.dll",SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        private static extern bool FreeLibrary(IntPtr module);
    }
}
