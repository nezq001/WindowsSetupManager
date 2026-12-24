using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;
using System.ServiceProcess;
using System.Text;
using System.Threading;

namespace Wsm
{
    public enum ServiceEventScanStatus { Completed, ReviewLimit, MatchLimit, TimeLimit, ReadTimedOut, Cancelled, ReadFailed }
    public enum ServiceEventDisplayStatus { Unavailable, Missing, Ambiguous, CanonicalOnly, Unique }
    public enum ServiceEventMatchKind { CanonicalName, DisplayName }

    public sealed class ServiceEventDiagnostic
    {
        public DateTime TimeUtc {get;internal set;}
        public int? EventId {get;internal set;}
        public long? RecordId {get;internal set;}
        public byte Level {get;internal set;}
        public ServiceEventMatchKind MatchKind {get;internal set;}
        public string Message {get;internal set;}
        public bool MetadataUnavailable {get;internal set;}
        public bool MessageUnavailable {get;internal set;}
        public bool MessageTruncated {get;internal set;}
    }

    public sealed class ServiceEventDiagnosticsResult
    {
        public string ServiceName {get;internal set;}
        public string CurrentDisplayName {get;internal set;}
        public ServiceEventDisplayStatus DisplayStatus {get;internal set;}
        public bool CanonicalNameAlsoDisplayName {get;internal set;}
        public DateTime WindowStartUtc {get;internal set;}
        public DateTime WindowEndUtc {get;internal set;}
        public TimeSpan Elapsed {get;internal set;}
        public ServiceEventScanStatus Status {get;internal set;}
        public int Reviewed {get;internal set;}
        public int FilteredOut {get;internal set;}
        public int UnavailableFields {get;internal set;}
        public int NoStructuredStringFields {get;internal set;}
        public int MetadataUnavailable {get;internal set;}
        public int MessagesUnavailable {get;internal set;}
        public int MessagesTruncated {get;internal set;}
        public ServiceEventDiagnostic[] Matches {get;internal set;}
        public string Error {get;internal set;}
        public string IdentityError {get;internal set;}
        public bool IsPartial
        {
            get{return Status!=ServiceEventScanStatus.Completed||UnavailableFields!=0||MetadataUnavailable!=0||
                MessagesUnavailable!=0||MessagesTruncated!=0||DisplayStatus==ServiceEventDisplayStatus.Unavailable||
                DisplayStatus==ServiceEventDisplayStatus.Missing||DisplayStatus==ServiceEventDisplayStatus.Ambiguous||
                CanonicalNameAlsoDisplayName;}
        }
    }

    internal sealed class ServiceEventName
    {
        internal string Name,DisplayName;
    }
    internal sealed class ServiceEventLimits
    {
        internal int ReviewLimit=2000,MatchLimit=100,PropertyLimit=128,MessageLimit=4096;
        internal TimeSpan Budget=TimeSpan.FromSeconds(15),PerRead=TimeSpan.FromSeconds(2);
    }
    internal interface IServiceEventRecord : IDisposable
    {
        string ProviderName {get;}
        string LogName {get;}
        byte? Level {get;}
        DateTime? TimeCreated {get;}
        int Id {get;}
        long? RecordId {get;}
        object[] StructuredFields();
        string FormatMessage();
    }
    internal interface IServiceEventReader : IDisposable
    {
        IServiceEventRecord Read(TimeSpan timeout,CancellationToken cancellation);
        void VerifyComplete();
    }

    public static class ServiceEventDiagnostics
    {
        internal const string LogName="System",ProviderName="Service Control Manager";
        internal const int MaxProperties=128;
        // Fixed query. A service's name and display name never become XPath.
        internal const string QueryFilter="*[System[Provider[@Name='Service Control Manager'] and (Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= 604800000]]]";

        public static bool ValidServiceName(string name)
        {
            return !String.IsNullOrWhiteSpace(name)&&name.Length<=256&&
                name.IndexOf('\\')<0&&name.IndexOf('/')<0&&!name.Any(Char.IsControl);
        }
        public static ServiceEventDiagnosticsResult Read(string serviceName,CancellationToken cancellation)
        {
            var watch=Stopwatch.StartNew();
            var limits=new ServiceEventLimits();
            return ReadCore(serviceName,token=>ReadNames(token,()=>watch.Elapsed>=limits.Budget),
                ()=>new WindowsServiceEventReader(),DateTime.UtcNow,()=>watch.Elapsed,limits,cancellation);
        }

        internal static ServiceEventDiagnosticsResult ReadCore(string serviceName,Func<CancellationToken,ServiceEventName[]> names,
            Func<IServiceEventReader> readerFactory,DateTime utcNow,Func<TimeSpan> elapsed,ServiceEventLimits limits,
            CancellationToken cancellation)
        {
            if(!ValidServiceName(serviceName))throw new ArgumentException("A valid selected service name is required.");
            if(limits==null||limits.ReviewLimit<=0||limits.MatchLimit<=0||limits.PropertyLimit<=0||limits.MessageLimit<=0||
                limits.Budget<=TimeSpan.Zero||limits.PerRead<=TimeSpan.Zero)
                throw new ArgumentException("Invalid service event scan limits.");
            utcNow=utcNow.ToUniversalTime();
            var result=new ServiceEventDiagnosticsResult{ServiceName=serviceName,DisplayStatus=ServiceEventDisplayStatus.Unavailable,
                WindowEndUtc=utcNow,WindowStartUtc=utcNow.AddDays(-7),Matches=new ServiceEventDiagnostic[0]};
            var matches=new List<ServiceEventDiagnostic>();
            try{
                if(cancellation.IsCancellationRequested){result.Status=ServiceEventScanStatus.Cancelled;return result;}
                try{ResolveDisplay(result,names(cancellation));}
                catch(Exception error){
                    result.DisplayStatus=ServiceEventDisplayStatus.Unavailable;
                    result.IdentityError=BoundError(error);
                }
                if(cancellation.IsCancellationRequested){result.Status=ServiceEventScanStatus.Cancelled;return result;}
                if(elapsed()>=limits.Budget){result.Status=ServiceEventScanStatus.TimeLimit;return result;}
                using(var reader=readerFactory()){
                    if(reader==null)throw new InvalidOperationException("The service event reader is unavailable.");
                    while(true){
                        if(cancellation.IsCancellationRequested){result.Status=ServiceEventScanStatus.Cancelled;break;}
                        if(matches.Count>=limits.MatchLimit){result.Status=ServiceEventScanStatus.MatchLimit;break;}
                        if(result.Reviewed>=limits.ReviewLimit){result.Status=ServiceEventScanStatus.ReviewLimit;break;}
                        TimeSpan remaining=limits.Budget-elapsed();
                        if(remaining<=TimeSpan.Zero){result.Status=ServiceEventScanStatus.TimeLimit;break;}
                        TimeSpan timeout=remaining<limits.PerRead?remaining:limits.PerRead;
                        using(var record=reader.Read(timeout,cancellation)){
                            if(record==null){
                                if(cancellation.IsCancellationRequested)result.Status=ServiceEventScanStatus.Cancelled;
                                else{
                                    reader.VerifyComplete();
                                    result.Status=elapsed()>=limits.Budget?ServiceEventScanStatus.TimeLimit:ServiceEventScanStatus.Completed;
                                }
                                break;
                            }
                            result.Reviewed++;
                            if(cancellation.IsCancellationRequested){result.Status=ServiceEventScanStatus.Cancelled;break;}
                            if(elapsed()>=limits.Budget){result.Status=ServiceEventScanStatus.TimeLimit;break;}
                            var match=MatchRecord(record,result,limits,cancellation,elapsed);
                            if(match!=null)matches.Add(match);
                        }
                    }
                }
            }catch(System.TimeoutException error){
                result.Status=cancellation.IsCancellationRequested?ServiceEventScanStatus.Cancelled:
                    elapsed()>=limits.Budget?ServiceEventScanStatus.TimeLimit:ServiceEventScanStatus.ReadTimedOut;
                if(result.Status!=ServiceEventScanStatus.Cancelled)result.Error=BoundError(error);
            }catch(Exception error){
                result.Status=cancellation.IsCancellationRequested?ServiceEventScanStatus.Cancelled:
                    elapsed()>=limits.Budget?ServiceEventScanStatus.TimeLimit:ServiceEventScanStatus.ReadFailed;
                if(result.Status!=ServiceEventScanStatus.Cancelled)result.Error=BoundError(error);
            }finally{
                result.Matches=matches.OrderByDescending(item=>item.TimeUtc).ThenByDescending(item=>item.RecordId).ToArray();
                result.Elapsed=elapsed();
            }
            return result;
        }

        private static ServiceEventName[] ReadNames(CancellationToken cancellation,Func<bool> budgetExpired)
        {
            var controllers=new List<ServiceController>();
            try{
                cancellation.ThrowIfCancellationRequested();
                controllers.AddRange(ServiceController.GetServices());
                cancellation.ThrowIfCancellationRequested();
                if(budgetExpired())throw new System.TimeoutException("Service name lookup exceeded the scan budget.");
                controllers.AddRange(ServiceController.GetDevices());
                var names=new List<ServiceEventName>();
                foreach(var controller in controllers){
                    cancellation.ThrowIfCancellationRequested();
                    if(budgetExpired())throw new System.TimeoutException("Service name lookup exceeded the scan budget.");
                    names.Add(new ServiceEventName{Name=controller.ServiceName,DisplayName=controller.DisplayName});
                }
                return names.ToArray();
            }finally{foreach(var controller in controllers)controller.Dispose();}
        }
        private static bool Same(string first,string second)
        {
            return String.Equals(first,second,StringComparison.OrdinalIgnoreCase);
        }
        private static void ResolveDisplay(ServiceEventDiagnosticsResult result,ServiceEventName[] names)
        {
            if(names==null||names.Any(item=>item==null||String.IsNullOrWhiteSpace(item.Name)||String.IsNullOrWhiteSpace(item.DisplayName)))
                return;
            var current=names.Where(item=>Same(item.Name,result.ServiceName)).ToArray();
            var other=names.Where(item=>!Same(item.Name,result.ServiceName)).ToArray();
            result.CanonicalNameAlsoDisplayName=other.Any(item=>Same(item.DisplayName,result.ServiceName));
            if(current.Length==0){result.DisplayStatus=ServiceEventDisplayStatus.Missing;return;}
            if(current.Length!=1){result.DisplayStatus=ServiceEventDisplayStatus.Ambiguous;return;}
            string display=current[0].DisplayName;
            if(display.Length>256||display.Any(Char.IsControl))return;
            result.CurrentDisplayName=display;
            if(Same(display,result.ServiceName)){
                result.DisplayStatus=ServiceEventDisplayStatus.CanonicalOnly;return;
            }
            result.DisplayStatus=other.Any(item=>Same(item.DisplayName,display)||Same(item.Name,display))?
                ServiceEventDisplayStatus.Ambiguous:ServiceEventDisplayStatus.Unique;
        }

        private static ServiceEventDiagnostic MatchRecord(IServiceEventRecord record,ServiceEventDiagnosticsResult result,
            ServiceEventLimits limits,CancellationToken cancellation,Func<TimeSpan> elapsed)
        {
            byte level;
            DateTime timeUtc;
            object[] fields;
            try{
                string provider=record.ProviderName,log=record.LogName;
                byte? eventLevel=record.Level;
                DateTime? time=record.TimeCreated;
                if(String.IsNullOrEmpty(provider)||String.IsNullOrEmpty(log)||!eventLevel.HasValue||!time.HasValue){
                    result.UnavailableFields++;return null;
                }
                level=eventLevel.Value;timeUtc=time.Value.ToUniversalTime();
                if(provider!=ProviderName||log!=LogName||(level!=2&&level!=3)||
                    timeUtc<result.WindowStartUtc||timeUtc>result.WindowEndUtc){
                    result.FilteredOut++;return null;
                }
                fields=record.StructuredFields();
                if(fields==null){result.UnavailableFields++;return null;}
            }catch(Exception){
                result.UnavailableFields++;return null;
            }
            if(fields.Length>limits.PropertyLimit)result.UnavailableFields++;
            bool anyString=false,canonical=false,display=false;
            foreach(object field in fields.Take(limits.PropertyLimit)){
                var text=field as string;
                if(String.IsNullOrEmpty(text))continue;
                anyString=true;
                if(Same(text,result.ServiceName)){canonical=true;break;}
                if(result.DisplayStatus==ServiceEventDisplayStatus.Unique&&Same(text,result.CurrentDisplayName))display=true;
            }
            if(!anyString)result.NoStructuredStringFields++;
            if(!canonical&&!display)return null;
            var matched=new ServiceEventDiagnostic{TimeUtc=timeUtc,Level=level,
                MatchKind=canonical?ServiceEventMatchKind.CanonicalName:ServiceEventMatchKind.DisplayName};
            try{matched.EventId=record.Id;}catch(Exception){matched.MetadataUnavailable=true;}
            try{matched.RecordId=record.RecordId;}catch(Exception){matched.MetadataUnavailable=true;}
            if(!matched.RecordId.HasValue)matched.MetadataUnavailable=true;
            if(matched.MetadataUnavailable)result.MetadataUnavailable++;

            // Message formatting is only for already matched structured data.
            // It is a synchronous local Windows operation and is never used to
            // determine whether a service was mentioned.
            if(!cancellation.IsCancellationRequested&&elapsed()<limits.Budget){
                try{
                    string message=record.FormatMessage();
                    if(!String.IsNullOrWhiteSpace(message)){
                        matched.MessageTruncated=message.Length>limits.MessageLimit;
                        matched.Message=matched.MessageTruncated?message.Substring(0,limits.MessageLimit):message;
                    }
                }catch(Exception){}
            }
            matched.MessageUnavailable=String.IsNullOrEmpty(matched.Message);
            if(matched.MessageUnavailable)result.MessagesUnavailable++;
            if(matched.MessageTruncated)result.MessagesTruncated++;
            return matched;
        }
        private static string BoundError(Exception error)
        {
            string message=error.GetBaseException().Message;
            return String.IsNullOrEmpty(message)?error.GetType().Name:
                message.Length>1024?message.Substring(0,1024):message;
        }

        private sealed class WindowsServiceEventReader : IServiceEventReader
        {
            private readonly EventLogReader reader;
            internal WindowsServiceEventReader()
            {
                var query=new EventLogQuery(LogName,PathType.LogName,QueryFilter){
                    ReverseDirection=true,TolerateQueryErrors=false,Session=EventLogSession.GlobalSession
                };
                reader=new EventLogReader(query){BatchSize=16};
            }
            public IServiceEventRecord Read(TimeSpan timeout,CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                using(cancellation.Register(CancelRead)){
                    cancellation.ThrowIfCancellationRequested();
                    var record=reader.ReadEvent(timeout);
                    return record==null?null:new WindowsServiceEventRecord(record);
                }
            }
            private void CancelRead()
            {
                try{reader.CancelReading();}
                catch(Exception){} // Completion or disposal may have won the race.
            }
            public void VerifyComplete()
            {
                foreach(var status in reader.LogStatus)
                    if(status.StatusCode!=0)throw new InvalidOperationException("Windows event log query status "+status.StatusCode.ToString(CultureInfo.InvariantCulture)+".");
            }
            public void Dispose(){reader.Dispose();}
        }
        private sealed class WindowsServiceEventRecord : IServiceEventRecord
        {
            private readonly EventRecord record;
            internal WindowsServiceEventRecord(EventRecord record){this.record=record;}
            public string ProviderName {get{return record.ProviderName;}}
            public string LogName {get{return record.LogName;}}
            public byte? Level {get{return record.Level;}}
            public DateTime? TimeCreated {get{return record.TimeCreated;}}
            public int Id {get{return record.Id;}}
            public long? RecordId {get{return record.RecordId;}}
            public object[] StructuredFields()
            {
                var properties=record.Properties;
                return properties==null?null:properties.Take(MaxProperties+1).Select(item=>item==null?null:item.Value).ToArray();
            }
            public string FormatMessage(){return record.FormatDescription();}
            public void Dispose(){record.Dispose();}
        }

        private static string T(bool en,string ru,string english){return en?english:ru;}
        public static string Report(ServiceEventDiagnosticsResult result,bool en)
        {
            if(result==null)throw new ArgumentNullException("result");
            var report=new StringBuilder();
            report.AppendLine(T(en,"Последние события службы","Recent service events")+" — "+result.ServiceName);
            report.AppendLine(T(en,"Журнал System · Service Control Manager · ошибки и предупреждения",
                "System log · Service Control Manager · errors and warnings"));
            report.AppendLine(T(en,"Период (UTC): ","Window (UTC): ")+
                result.WindowStartUtc.ToString("u",CultureInfo.InvariantCulture)+" — "+result.WindowEndUtc.ToString("u",CultureInfo.InvariantCulture));
            if(!String.IsNullOrEmpty(result.CurrentDisplayName))
                report.AppendLine(T(en,"Текущее отображаемое имя: ","Current display name: ")+result.CurrentDisplayName);
            switch(result.DisplayStatus){
                case ServiceEventDisplayStatus.Unique:
                    report.AppendLine(T(en,"Проверено уникальное отображаемое имя и имя службы.",
                        "Matching uses the service name and its verified-unique current display name."));break;
                case ServiceEventDisplayStatus.Ambiguous:
                    report.AppendLine(T(en,"Отображаемое имя неоднозначно. Поиск использует только точное имя службы.",
                        "Display-name association is ambiguous. Matching uses the exact service name only."));break;
                case ServiceEventDisplayStatus.Missing:
                    report.AppendLine(T(en,"Служба отсутствует в текущем списке. Поиск использует сохранённое точное имя службы.",
                        "Service is absent from current inventory. Matching uses the selected exact service name."));break;
                case ServiceEventDisplayStatus.CanonicalOnly:
                    report.AppendLine(T(en,"Отображаемое имя совпадает с именем службы.",
                        "Current display name is the same as the service name."));break;
                default:
                    report.AppendLine(T(en,"Уникальное текущее отображаемое имя не подтверждено. Поиск использует только точное имя службы.",
                        "A unique current display name could not be verified. Matching uses the exact service name only."));break;
            }
            if(result.CanonicalNameAlsoDisplayName)
                report.AppendLine(T(en,"Имя выбранной службы также встречается как отображаемое имя другой службы. Упоминания неоднозначны.",
                    "The selected service name is also another service's display name. Exact-name mentions can be ambiguous."));
            if(!String.IsNullOrEmpty(result.IdentityError))report.AppendLine(result.IdentityError);
            report.AppendLine();
            string status;
            switch(result.Status){
                case ServiceEventScanStatus.Completed:status=T(en,"Чтение результатов запроса завершено","Query results exhausted");break;
                case ServiceEventScanStatus.ReviewLimit:status=T(en,"Достигнут предел чтения записей","Record review limit reached");break;
                case ServiceEventScanStatus.MatchLimit:status=T(en,"Достигнут предел совпадений","Match limit reached");break;
                case ServiceEventScanStatus.TimeLimit:status=T(en,"Достигнут предел времени чтения","Scan time limit reached");break;
                case ServiceEventScanStatus.ReadTimedOut:status=T(en,"Операция чтения превысила время ожидания","Event read timed out");break;
                case ServiceEventScanStatus.Cancelled:status=T(en,"Чтение отменено","Read canceled");break;
                default:status=T(en,"Не удалось прочитать журнал полностью","Event log read failed");break;
            }
            report.AppendLine(status+(result.IsPartial?T(en," · Частичный результат"," · Partial result"):""));
            report.AppendLine(T(en,"Время чтения: ","Elapsed: ")+result.Elapsed.TotalSeconds.ToString("F1",CultureInfo.InvariantCulture)+
                T(en," с"," s"));
            report.AppendLine(T(en,"Прочитано записей: ","Records read: ")+result.Reviewed+"  ·  "+
                T(en,"Совпадений: ","Matches: ")+result.Matches.Length);
            if(result.FilteredOut>0)report.AppendLine(T(en,"Записей вне фильтра: ","Records outside filters: ")+result.FilteredOut);
            if(result.UnavailableFields>0)report.AppendLine(T(en,"Записей с недоступными или ограниченными полями: ","Records with unavailable or capped fields: ")+result.UnavailableFields);
            if(result.NoStructuredStringFields>0)report.AppendLine(T(en,"Без доступных строковых полей: ","Without usable structured string fields: ")+result.NoStructuredStringFields);
            if(result.MetadataUnavailable>0)report.AppendLine(T(en,"Совпадений с неполными метаданными: ","Matches with incomplete metadata: ")+result.MetadataUnavailable);
            if(result.MessagesUnavailable>0)report.AppendLine(T(en,"Сообщения недоступны: ","Messages unavailable: ")+result.MessagesUnavailable);
            if(result.MessagesTruncated>0)report.AppendLine(T(en,"Сообщения сокращены: ","Messages truncated: ")+result.MessagesTruncated);
            if(!String.IsNullOrEmpty(result.Error))report.AppendLine(result.Error);
            report.AppendLine();
            report.AppendLine(T(en,"Совпадение означает точное упоминание имени в структурированном поле события. Оно само по себе не устанавливает причину ошибки.",
                "A match indicates an exact name mention in a structured event field. It does not establish the cause of the error."));
            if(result.Matches.Length==0){
                report.AppendLine(T(en,"В прочитанной части журнала совпадения не обнаружены.","No matching structured name was observed in the records read."));
                return report.ToString();
            }
            foreach(var item in result.Matches){
                report.AppendLine();
                report.AppendLine(item.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz")+"  ·  "+
                    (item.Level==2?T(en,"Ошибка","Error"):T(en,"Предупреждение","Warning"))+"  ·  "+
                    T(en,"Код события ","Event ID ")+(item.EventId.HasValue?item.EventId.Value.ToString(CultureInfo.InvariantCulture):T(en,"недоступен","unavailable")));
                report.AppendLine((item.RecordId.HasValue?T(en,"Запись ","Record ")+item.RecordId.Value.ToString(CultureInfo.InvariantCulture):
                    T(en,"Идентификатор записи недоступен","Record ID unavailable"))+"  ·  "+
                    (item.MatchKind==ServiceEventMatchKind.CanonicalName?T(en,"Упоминание имени службы","Service-name mention"):
                        T(en,"Упоминание отображаемого имени","Display-name mention")));
                if(item.MessageUnavailable)report.AppendLine(T(en,"Сообщение события недоступно.","Event message unavailable."));
                else{
                    report.AppendLine(item.Message);
                    if(item.MessageTruncated)report.AppendLine(T(en,"[Сообщение сокращено до предела вывода]","[Message truncated at output limit]"));
                }
            }
            return report.ToString();
        }
    }
}
