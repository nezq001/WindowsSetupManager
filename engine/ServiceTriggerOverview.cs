using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Wsm
{
    public enum ServiceTriggerReadStatus { Available, Unavailable, Cancelled }
    public sealed class ServiceTriggerRecord
    {
        public uint Action {get;internal set;}
        public uint Type {get;internal set;}
        public Guid? Subtype {get;internal set;}
        public uint DataItemCount {get;internal set;}
    }
    public sealed class ServiceTriggerResult
    {
        public string ServiceName {get;internal set;}
        public DateTime ObservedUtc {get;internal set;}
        public ServiceTriggerReadStatus Status {get;internal set;}
        public ServiceTriggerRecord[] Records {get;internal set;}
        public string Detail {get;internal set;}
    }

    public static class ServiceTriggerOverview
    {
        // QueryServiceConfig2W documents a maximum buffer of 8 KiB.
        internal const int MaxBuffer=8192;
        [StructLayout(LayoutKind.Sequential)]
        internal struct TriggerInfo
        {
            public uint Count;
            public IntPtr Triggers;
            public IntPtr Reserved;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Trigger
        {
            public uint Type,Action;
            public IntPtr Subtype;
            public uint DataCount;
            public IntPtr Data;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct DataItem
        {
            public uint Type,Size;
            public IntPtr Bytes;
        }
        private static void RequireRange(IntPtr buffer,int length,IntPtr address,long size)
        {
            // Native addresses are unsigned values; subtraction avoids address addition overflow.
            ulong start=unchecked((ulong)buffer.ToInt64()),at=unchecked((ulong)address.ToInt64());
            if(address==IntPtr.Zero||size<0||at<start||at-start>(ulong)length||
                (ulong)size>(ulong)length-(at-start))
                throw new InvalidDataException("Service trigger metadata is outside the query buffer.");
        }
        internal static ServiceTriggerRecord[] Parse(IntPtr buffer,int length,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            int headerSize=Marshal.SizeOf(typeof(TriggerInfo)),rowSize=Marshal.SizeOf(typeof(Trigger)),
                dataSize=Marshal.SizeOf(typeof(DataItem));
            if(buffer==IntPtr.Zero||length<headerSize||length>MaxBuffer)
                throw new InvalidDataException("Invalid service trigger query buffer size.");
            var header=(TriggerInfo)Marshal.PtrToStructure(buffer,typeof(TriggerInfo));
            if(header.Reserved!=IntPtr.Zero)throw new InvalidDataException("Unexpected reserved service trigger metadata.");
            if(header.Count==0)return new ServiceTriggerRecord[0];
            RequireRange(buffer,length,header.Triggers,(long)rowSize*header.Count);
            var records=new ServiceTriggerRecord[(int)header.Count];
            long totalItems=0;
            for(int index=0;index<records.Length;index++){
                cancellation.ThrowIfCancellationRequested();
                var row=(Trigger)Marshal.PtrToStructure(IntPtr.Add(header.Triggers,index*rowSize),typeof(Trigger));
                Guid? subtype=null;
                if(row.Subtype!=IntPtr.Zero){
                    RequireRange(buffer,length,row.Subtype,16);
                    subtype=(Guid)Marshal.PtrToStructure(row.Subtype,typeof(Guid));
                }
                if(row.DataCount!=0){
                    RequireRange(buffer,length,row.Data,(long)dataSize*row.DataCount);
                    totalItems+=row.DataCount;
                    if(totalItems>length/dataSize)throw new InvalidDataException("Service trigger data item limit exceeded.");
                    // Check the extent of each payload. Never read or return payload contents.
                    for(int dataIndex=0;dataIndex<(int)row.DataCount;dataIndex++){
                        cancellation.ThrowIfCancellationRequested();
                        var item=(DataItem)Marshal.PtrToStructure(IntPtr.Add(row.Data,dataIndex*dataSize),typeof(DataItem));
                        if(item.Size!=0)RequireRange(buffer,length,item.Bytes,item.Size);
                    }
                }
                records[index]=new ServiceTriggerRecord{Action=row.Action,Type=row.Type,Subtype=subtype,DataItemCount=row.DataCount};
            }
            return records;
        }
        public static ServiceTriggerResult Read(string serviceName,CancellationToken cancellation)
        {
            if(!ServiceEventDiagnostics.ValidServiceName(serviceName))throw new ArgumentException("Invalid service name.");
            var result=new ServiceTriggerResult{ServiceName=serviceName,Records=new ServiceTriggerRecord[0],
                Status=ServiceTriggerReadStatus.Unavailable};
            IntPtr manager=IntPtr.Zero,service=IntPtr.Zero,buffer=IntPtr.Zero;
            try{
                cancellation.ThrowIfCancellationRequested();
                manager=OpenSCManagerW(null,null,1); // SC_MANAGER_CONNECT
                if(manager==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
                cancellation.ThrowIfCancellationRequested();
                service=OpenServiceW(manager,serviceName,1); // SERVICE_QUERY_CONFIG only
                if(service==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
                cancellation.ThrowIfCancellationRequested();
                buffer=Marshal.AllocHGlobal(MaxBuffer);
                Marshal.Copy(new byte[MaxBuffer],0,buffer,MaxBuffer);
                uint required;
                if(!QueryServiceConfig2W(service,8,buffer,MaxBuffer,out required)) // SERVICE_CONFIG_TRIGGER_INFO
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                cancellation.ThrowIfCancellationRequested();
                result.Records=Parse(buffer,MaxBuffer,cancellation);
                cancellation.ThrowIfCancellationRequested();
                result.Status=ServiceTriggerReadStatus.Available;
            }catch(OperationCanceledException){
                result.Status=ServiceTriggerReadStatus.Cancelled;result.Records=new ServiceTriggerRecord[0];
            }catch(Exception error){
                if(cancellation.IsCancellationRequested)result.Status=ServiceTriggerReadStatus.Cancelled;
                else{
                    string detail=error.GetBaseException().Message;
                    result.Detail=detail.Length>512?detail.Substring(0,512):detail;
                }
                result.Records=new ServiceTriggerRecord[0];
            }finally{
                result.ObservedUtc=DateTime.UtcNow;
                if(buffer!=IntPtr.Zero)Marshal.FreeHGlobal(buffer);
                if(service!=IntPtr.Zero)CloseServiceHandle(service);
                if(manager!=IntPtr.Zero)CloseServiceHandle(manager);
            }
            return result;
        }

        private static string T(bool en,string ru,string english){return en?english:ru;}
        private static string ActionLabel(uint action,bool en)
        {
            switch(action){
                case 1:return T(en,"Запуск службы","Start service");
                case 2:return T(en,"Остановка службы","Stop service");
                default:return T(en,"Неизвестное действие","Unknown action");
            }
        }
        private static string TypeLabel(uint type,bool en)
        {
            switch(type){
                case 1:return T(en,"Появление интерфейса устройства","Device interface arrival");
                case 2:return T(en,"Доступность IP-адреса","IP address availability");
                case 3:return T(en,"Членство в домене","Domain membership");
                case 4:return T(en,"Событие порта брандмауэра","Firewall port event");
                case 5:return T(en,"Групповая политика","Group policy");
                case 6:return T(en,"Сетевой конечный пункт","Network endpoint");
                case 20:return T(en,"Пользовательское событие ETW","Custom ETW event");
                default:return T(en,"Неизвестный тип","Unknown type");
            }
        }
        private static string SubtypeLabel(uint type,Guid subtype,bool en)
        {
            string id=subtype.ToString("D");
            switch(type){
                case 2:
                    if(id=="4f27f2de-14e2-430b-a549-7cd48cbc8245")return T(en,"Появление первого IP-адреса","First IP address arrival");
                    if(id=="cc4ba62a-162e-4648-847a-b6bdf993e335")return T(en,"Удаление последнего IP-адреса","Last IP address removal");
                    break;
                case 3:
                    if(id=="1ce20aba-9851-4421-9430-1ddeb766e809")return T(en,"Вступление в домен","Domain join");
                    if(id=="ddaf516e-58c2-4866-9574-c3b615d42ea1")return T(en,"Выход из домена","Domain leave");
                    break;
                case 4:
                    if(id=="b7569e07-8421-4ee0-ad10-86915afdad09")return T(en,"Открытие порта","Port opened");
                    if(id=="a144ed38-8e12-4de4-9d96-e64740b1a524")return T(en,"Закрытие порта","Port closed");
                    break;
                case 5:
                    if(id=="659fcae6-5bdb-4da9-b1ff-ca2a178d46e0")return T(en,"Политика компьютера","Machine policy");
                    if(id=="54fb46c8-f089-464c-b1fd-59d1b62c3b50")return T(en,"Политика пользователя","User policy");
                    break;
                case 6:
                    if(id=="1f81d131-3fac-4537-9e0c-7e7b0c2f4b55")return T(en,"Именованный канал","Named pipe");
                    if(id=="bc90d167-9470-4139-a9ba-be0bbbf5b74d")return T(en,"Интерфейс RPC","RPC interface");
                    break;
                case 1:return T(en,"GUID класса интерфейса устройства","Device interface class GUID");
                case 20:return T(en,"GUID поставщика ETW","ETW provider GUID");
            }
            return T(en,"Подтип не распознан","Unrecognized subtype");
        }
        public static string Report(ServiceTriggerResult result,bool en)
        {
            if(result==null)throw new ArgumentNullException("result");
            var report=new StringBuilder();
            report.AppendLine(T(en,"Триггеры службы","Service triggers")+" — "+result.ServiceName);
            report.AppendLine(T(en,"Наблюдение (UTC): ","Observed (UTC): ")+result.ObservedUtc.ToString("u",CultureInfo.InvariantCulture));
            report.AppendLine(T(en,"Службы с ручным типом запуска могут запускаться по событиям Windows. Конфигурация триггеров отражает наблюдение, а не причину текущего состояния службы.",
                "Services with manual startup can start in response to Windows events. Trigger configuration is an observation, independent of the cause of the service’s current state."));
            if(result.Status==ServiceTriggerReadStatus.Cancelled)report.AppendLine(T(en,"Проверка отменена.","Review canceled."));
            else if(result.Status==ServiceTriggerReadStatus.Unavailable){
                report.AppendLine(T(en,"Конфигурация триггеров недоступна.","Trigger configuration unavailable."));
                if(!String.IsNullOrEmpty(result.Detail))report.AppendLine(result.Detail);
            }else{
                report.AppendLine(T(en,"Записей триггеров: ","Trigger records: ")+result.Records.Length);
                if(result.Records.Length==0)report.AppendLine(T(en,"Windows не вернула настроенных триггеров.","Windows returned no configured triggers."));
                foreach(var row in result.Records){
                    report.AppendLine();
                    report.AppendLine(ActionLabel(row.Action,en)+" ["+row.Action+"]");
                    report.AppendLine(TypeLabel(row.Type,en)+" ["+row.Type+"]");
                    report.AppendLine(T(en,"Подтип: ","Subtype: ")+(row.Subtype.HasValue?
                        row.Subtype.Value.ToString("D")+" — "+SubtypeLabel(row.Type,row.Subtype.Value,en):T(en,"GUID отсутствует","No GUID returned")));
                    report.AppendLine(T(en,"Элементов данных условия: ","Condition data items: ")+row.DataItemCount);
                }
                report.AppendLine();
                report.AppendLine(T(en,"Содержимое элементов данных условия скрыто.","Condition data contents are omitted."));
            }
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
