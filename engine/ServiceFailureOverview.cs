using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Wsm
{
    public enum ServiceFailureReadStatus { Available, Partial, Unavailable, Cancelled }
    public sealed class ServiceFailureAction
    {
        public uint Type {get;internal set;}
        public uint DelayMilliseconds {get;internal set;}
    }
    public sealed class ServiceFailurePolicy
    {
        public uint ResetSeconds {get;internal set;}
        public bool CommandPresent {get;internal set;}
        public bool RebootMessagePresent {get;internal set;}
        public ServiceFailureAction[] Actions {get;internal set;}
    }
    public sealed class ServiceFailureResult
    {
        public string ServiceName {get;internal set;}
        public DateTime ObservedUtc {get;internal set;}
        public ServiceFailureReadStatus Status {get;internal set;}
        public ServiceFailurePolicy Policy {get;internal set;}
        public bool? NonCrashFailures {get;internal set;}
        public string PolicyError {get;internal set;}
        public string FlagError {get;internal set;}
    }
    public static class ServiceFailureOverview
    {
        internal const int MaxBuffer=8192;
        [StructLayout(LayoutKind.Sequential)]
        internal struct FailureActions
        {
            public uint ResetSeconds;
            public IntPtr RebootMessage,Command;
            public uint Count;
            public IntPtr Actions;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeAction
        {
            public uint Type,Delay;
        }
        private static int Offset(IntPtr buffer,int length,IntPtr address,long size)
        {
            ulong start=unchecked((ulong)buffer.ToInt64()),at=unchecked((ulong)address.ToInt64());
            if(address==IntPtr.Zero||size<0||at<start||at-start>(ulong)length||(ulong)size>(ulong)length-(at-start))
                throw new InvalidDataException("Service failure policy metadata is outside the query buffer.");
            return (int)(at-start);
        }
        private static bool StringPresent(IntPtr buffer,int length,IntPtr address,CancellationToken cancellation)
        {
            if(address==IntPtr.Zero)return false;
            int offset=Offset(buffer,length,address,2);
            if(offset%2!=0)throw new InvalidDataException("Unaligned failure policy string.");
            // Check only for presence and termination; never construct or retain a string.
            for(int index=offset;index<=length-2;index+=2){
                cancellation.ThrowIfCancellationRequested();
                if(Marshal.ReadInt16(buffer,index)==0)return index!=offset;
            }
            throw new InvalidDataException("Unterminated failure policy string.");
        }
        internal static ServiceFailurePolicy ParsePolicy(IntPtr buffer,int length,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            int headerSize=Marshal.SizeOf(typeof(FailureActions)),actionSize=Marshal.SizeOf(typeof(NativeAction));
            if(buffer==IntPtr.Zero||length<headerSize||length>MaxBuffer)
                throw new InvalidDataException("Invalid service failure policy buffer.");
            var header=(FailureActions)Marshal.PtrToStructure(buffer,typeof(FailureActions));
            var command=StringPresent(buffer,length,header.Command,cancellation);
            var message=StringPresent(buffer,length,header.RebootMessage,cancellation);
            var actions=new ServiceFailureAction[0];
            if(header.Count!=0){
                int offset=Offset(buffer,length,header.Actions,(long)actionSize*header.Count);
                if(offset%4!=0)throw new InvalidDataException("Unaligned service failure action array.");
                actions=new ServiceFailureAction[(int)header.Count];
                for(int index=0;index<actions.Length;index++){
                    cancellation.ThrowIfCancellationRequested();
                    var action=(NativeAction)Marshal.PtrToStructure(IntPtr.Add(header.Actions,index*actionSize),typeof(NativeAction));
                    actions[index]=new ServiceFailureAction{Type=action.Type,DelayMilliseconds=action.Delay};
                }
            }
            return new ServiceFailurePolicy{ResetSeconds=header.ResetSeconds,CommandPresent=command,RebootMessagePresent=message,Actions=actions};
        }
        internal static bool ParseFlag(IntPtr buffer,int length)
        {
            if(buffer==IntPtr.Zero||length<4||length>MaxBuffer)throw new InvalidDataException("Invalid service failure flag buffer.");
            return Marshal.ReadInt32(buffer)!=0; // Win32 BOOL
        }
        private static T Query<T>(IntPtr service,uint level,Func<IntPtr,int,T> parse,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            IntPtr buffer=Marshal.AllocHGlobal(MaxBuffer);
            try{
                Marshal.Copy(new byte[MaxBuffer],0,buffer,MaxBuffer);
                uint required;
                if(!QueryServiceConfig2W(service,level,buffer,MaxBuffer,out required))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                cancellation.ThrowIfCancellationRequested();
                return parse(buffer,MaxBuffer);
            }finally{Marshal.FreeHGlobal(buffer);}
        }
        private static string Bound(Exception error)
        {
            string message=error.GetBaseException().Message;
            return message.Length>512?message.Substring(0,512):message;
        }
        internal static ServiceFailureResult ReadCore(string name,Func<CancellationToken,ServiceFailurePolicy> policy,
            Func<CancellationToken,bool> flag,CancellationToken cancellation)
        {
            var result=new ServiceFailureResult{ServiceName=name,Status=ServiceFailureReadStatus.Unavailable};
            try{
                cancellation.ThrowIfCancellationRequested();
                try{result.Policy=policy(cancellation);}
                catch(Exception error){cancellation.ThrowIfCancellationRequested();result.PolicyError=Bound(error);}
                cancellation.ThrowIfCancellationRequested();
                try{result.NonCrashFailures=flag(cancellation);}
                catch(Exception error){cancellation.ThrowIfCancellationRequested();result.FlagError=Bound(error);}
                cancellation.ThrowIfCancellationRequested();
                result.Status=result.Policy!=null&&result.NonCrashFailures.HasValue?ServiceFailureReadStatus.Available:
                    result.Policy!=null||result.NonCrashFailures.HasValue?ServiceFailureReadStatus.Partial:ServiceFailureReadStatus.Unavailable;
            }catch(OperationCanceledException){result.Status=ServiceFailureReadStatus.Cancelled;}
            finally{result.ObservedUtc=DateTime.UtcNow;}
            return result;
        }
        public static ServiceFailureResult Read(string name,CancellationToken cancellation)
        {
            if(!ServiceEventDiagnostics.ValidServiceName(name))throw new ArgumentException("Invalid service name.");
            IntPtr manager=IntPtr.Zero,service=IntPtr.Zero;
            try{
                cancellation.ThrowIfCancellationRequested();
                manager=OpenSCManagerW(null,null,1);
                if(manager==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
                cancellation.ThrowIfCancellationRequested();
                service=OpenServiceW(manager,name,1); // SERVICE_QUERY_CONFIG only
                if(service==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
                return ReadCore(name,token=>Query(service,2,(buffer,length)=>ParsePolicy(buffer,length,token),token),
                    token=>Query(service,4,ParseFlag,token),cancellation);
            }catch(OperationCanceledException){
                return new ServiceFailureResult{ServiceName=name,ObservedUtc=DateTime.UtcNow,Status=ServiceFailureReadStatus.Cancelled};
            }catch(Exception error){
                return new ServiceFailureResult{ServiceName=name,ObservedUtc=DateTime.UtcNow,Status=ServiceFailureReadStatus.Unavailable,
                    PolicyError=Bound(error),FlagError=Bound(error)};
            }finally{
                if(service!=IntPtr.Zero)CloseServiceHandle(service);
                if(manager!=IntPtr.Zero)CloseServiceHandle(manager);
            }
        }
        private static string T(bool en,string ru,string english){return en?english:ru;}
        private static string YesNo(bool value,bool en){return value?T(en,"Да","Yes"):T(en,"Нет","No");}
        private static string ActionName(uint type,bool en)
        {
            switch(type){
                case 0:return T(en,"Нет действий","No action");
                case 1:return T(en,"Перезапуск службы","Restart service");
                case 2:return T(en,"Перезагрузка компьютера","Reboot computer");
                case 3:return T(en,"Выполнение команды","Run command");
                default:return T(en,"Неизвестное действие","Unknown action");
            }
        }
        public static string Report(ServiceFailureResult result,bool en)
        {
            if(result==null)throw new ArgumentNullException("result");
            var report=new StringBuilder();
            report.AppendLine(T(en,"Политика восстановления службы","Service failure policy")+" — "+result.ServiceName);
            report.AppendLine(T(en,"Наблюдение (UTC): ","Observed (UTC): ")+result.ObservedUtc.ToString("u",CultureInfo.InvariantCulture));
            report.AppendLine(T(en,"Сведения о настройках SCM получены в режиме чтения. Они могут измениться; выполнение действий зависит от состояния Windows.",
                "SCM configuration is observed read-only. It can change; whether an action runs depends on Windows state."));
            if(result.Status==ServiceFailureReadStatus.Cancelled)report.AppendLine(T(en,"Проверка отменена; наблюдения могут быть неполными.","Review canceled; observations may be incomplete."));
            else if(result.Status==ServiceFailureReadStatus.Partial)report.AppendLine(T(en,"Получены только часть настроек.","Only part of the configuration was available."));
            if(result.Policy==null){
                report.AppendLine(T(en,"Список действий недоступен.","Failure action policy unavailable."));
                if(!String.IsNullOrEmpty(result.PolicyError))report.AppendLine(result.PolicyError);
            }else{
                var policy=result.Policy;
                report.AppendLine(T(en,"Сброс счётчика после периода без сбоев (секунды): ","Reset failure count after failure-free period (seconds): ")+
                    (policy.ResetSeconds==UInt32.MaxValue?T(en,"Никогда","Never")+" [4294967295]":policy.ResetSeconds.ToString(CultureInfo.InvariantCulture)));
                report.AppendLine(T(en,"Настроена команда: ","Command present: ")+YesNo(policy.CommandPresent,en));
                report.AppendLine(T(en,"Настроено сообщение перезагрузки: ","Reboot message present: ")+YesNo(policy.RebootMessagePresent,en));
                report.AppendLine(T(en,"Действия по порядку сбоев: ","Actions in failure order: ")+policy.Actions.Length);
                if(policy.Actions.Length==0)report.AppendLine(T(en,"Нет настроенных действий.","No configured actions."));
                else{
                    for(int index=0;index<policy.Actions.Length;index++){
                        var action=policy.Actions[index];
                        report.AppendLine((index+1)+". "+ActionName(action.Type,en)+" ["+action.Type+"] — "+
                            T(en,"задержка (мс): ","delay (ms): ")+action.DelayMilliseconds);
                    }
                    report.AppendLine(T(en,"При последующих сбоях SCM повторяет последнее действие.","SCM repeats the last action for subsequent failures."));
                }
                report.AppendLine(T(en,"Содержимое команды и сообщения скрыто.","Command and message contents are omitted."));
            }
            report.AppendLine(T(en,"Действия при остановке с ненулевым кодом Win32: ","Actions after a reported stop with nonzero Win32 exit code: ")+
                (result.NonCrashFailures.HasValue?YesNo(result.NonCrashFailures.Value,en):T(en,"Недоступно","Unavailable")));
            if(!result.NonCrashFailures.HasValue&&!String.IsNullOrEmpty(result.FlagError))report.AppendLine(result.FlagError);
            report.AppendLine(T(en,"При незаявленной остановке действия применяются согласно политике. Флаг значим только при наличии действий; изменения флага вступают в силу после перезапуска Windows.",
                "Actions apply according to policy when the service process terminates without reporting a stop. The flag matters only when actions are configured; changes to the flag take effect after Windows restarts."));
            return report.ToString();
        }
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        private static extern IntPtr OpenSCManagerW(string machine,string database,uint access);
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        private static extern IntPtr OpenServiceW(IntPtr manager,string name,uint access);
        [DllImport("advapi32.dll",SetLastError=true,ExactSpelling=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryServiceConfig2W(IntPtr service,uint level,IntPtr buffer,int bytes,out uint required);
        [DllImport("advapi32.dll",SetLastError=true)]
        [return:MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseServiceHandle(IntPtr handle);
    }
}
