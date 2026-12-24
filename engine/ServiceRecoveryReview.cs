using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace Wsm
{
    public enum ServiceRecoveryReviewKind { StartupMode, RuntimeState }
    public enum ServiceRecoveryReviewStatus {
        NoRecord, FinalizeReviewable, ReverseReviewable, Unverified, Conflict, Pending,
        Interlocked, InterlockUnavailable, Blocked, JournalUnavailable, ObservationUnavailable, ChangedDuringReview, Cancelled
    }

    public sealed class ServiceRecoveryReviewItem
    {
        public ServiceRecoveryReviewKind Kind {get;internal set;}
        public ServiceRecoveryReviewStatus Status {get;internal set;}
        public bool RecordPresent {get;internal set;}
        public string BackupId {get;internal set;}
        public DateTime? CreatedUtc {get;internal set;}
        public int JournalVersion {get;internal set;}
        public bool VerifiedTarget {get;internal set;}
        public bool RestorePending {get;internal set;}
        public bool OtherJournalPresent {get;internal set;}
        public bool OtherJournalUnavailable {get;internal set;}
        public bool JournalChangedDuringReview {get;internal set;}
        public string ObservedRecoveryStatus {get;internal set;}
        public ServiceStartupMode? OriginalMode {get;internal set;}
        public ServiceStartupMode? TargetMode {get;internal set;}
        public ServiceStartupMode? ObservedMode {get;internal set;}
        public bool? OriginalDelayed {get;internal set;}
        public bool? ObservedDelayed {get;internal set;}
        public ServiceRuntimeState? OriginalState {get;internal set;}
        public ServiceRuntimeState? TargetState {get;internal set;}
        public ServiceRuntimeState? ObservedState {get;internal set;}
        public string[] ConfigurationDifferences {get;internal set;}
        public bool RunningIdentityDiffersOrUnavailable {get;internal set;}
        public string Detail {get;internal set;}
    }

    public sealed class ServiceRecoveryReviewResult
    {
        public string ServiceName {get;internal set;}
        public DateTime ObservedUtc {get;internal set;}
        public bool AdministratorSession {get;internal set;}
        public bool Cancelled {get;internal set;}
        public ServiceRecoveryReviewItem Startup {get;internal set;}
        public ServiceRecoveryReviewItem Runtime {get;internal set;}
    }

    // Fresh, read-only review of the two fixed service journals. The actual
    // mutation entry points retain their own approval, lock and revalidation.
    public static class ServiceRecoveryReview
    {
        private sealed class JournalRead<T> where T:class
        {
            internal T Record;
            internal string Error;
            internal bool Available {get{return Error==null;}}
        }

        public static ServiceRecoveryReviewResult Read(string name,CancellationToken cancellation)
        {
            var backend=new NativeServiceBackend();
            return ReadCore(name,backend,backend,new ServiceManager.RegistryServiceBackups(),
                new ServiceRuntimeManager.RegistryRuntimeBackups(),ServiceManager.Administrator,cancellation);
        }
        internal static ServiceRecoveryReviewResult ReadCore(string name,IServiceBackend startupBackend,IServiceRuntimeBackend runtimeBackend,
            IServiceBackupStore startupStore,IServiceRuntimeStore runtimeStore,bool administrator,CancellationToken cancellation)
        {
            if(!ServiceManager.Optional(name))throw new ArgumentException("Unsupported service recovery review name.");
            var result=new ServiceRecoveryReviewResult{ServiceName=name,AdministratorSession=administrator,
                Startup=Empty(ServiceRecoveryReviewKind.StartupMode),Runtime=Empty(ServiceRecoveryReviewKind.RuntimeState)};
            try{
                var startup=ReadJournal(()=>startupStore.Load(name),record=>ServiceManager.ValidateBackup(record,name),cancellation);
                var runtime=ReadJournal(()=>runtimeStore.Load(name),record=>ServiceRuntimeManager.ValidateBackup(record,name),cancellation);
                ReviewStartup(result.Startup,startup,runtime,startupBackend,name,cancellation);
                ReviewRuntime(result.Runtime,runtime,startup,runtimeBackend,name,cancellation);

                // A registry observation and the SCM observations are separate.
                // Detect any readable journal that changed during this review.
                var startupAfter=ReadJournal(()=>startupStore.Load(name),record=>ServiceManager.ValidateBackup(record,name),cancellation);
                var runtimeAfter=ReadJournal(()=>runtimeStore.Load(name),record=>ServiceRuntimeManager.ValidateBackup(record,name),cancellation);
                bool startupChanged=Changed(startup,startupAfter,(left,right)=>left.Matches(right));
                bool runtimeChanged=Changed(runtime,runtimeAfter,(left,right)=>left.Matches(right));
                if(startupChanged||runtimeChanged){
                    MarkChanged(result.Startup);
                    MarkChanged(result.Runtime);
                }
                cancellation.ThrowIfCancellationRequested();
            }catch(OperationCanceledException){
                result.Cancelled=true;
                MarkCancelled(result.Startup);MarkCancelled(result.Runtime);
            }finally{result.ObservedUtc=DateTime.UtcNow;}
            return result;
        }
        private static ServiceRecoveryReviewItem Empty(ServiceRecoveryReviewKind kind)
        {
            return new ServiceRecoveryReviewItem{Kind=kind,Status=ServiceRecoveryReviewStatus.Cancelled,ConfigurationDifferences=new string[0]};
        }
        private static JournalRead<T> ReadJournal<T>(Func<T> load,Action<T> validate,CancellationToken cancellation) where T:class
        {
            cancellation.ThrowIfCancellationRequested();
            try{
                var record=load();
                cancellation.ThrowIfCancellationRequested();
                if(record!=null)validate(record);
                return new JournalRead<T>{Record=record};
            }catch(Exception error){
                cancellation.ThrowIfCancellationRequested();
                return new JournalRead<T>{Error=BoundError(error)};
            }
        }
        private static bool Changed<T>(JournalRead<T> before,JournalRead<T> after,Func<T,T,bool> same) where T:class
        {
            if(!before.Available)return false;
            if(!after.Available)return true;
            return before.Record==null?after.Record!=null:after.Record==null||!same(before.Record,after.Record);
        }
        private static void MarkChanged(ServiceRecoveryReviewItem item)
        {
            item.JournalChangedDuringReview=true;
            if(item.Status!=ServiceRecoveryReviewStatus.JournalUnavailable&&item.Status!=ServiceRecoveryReviewStatus.Cancelled)
                item.Status=ServiceRecoveryReviewStatus.ChangedDuringReview;
        }
        private static void MarkCancelled(ServiceRecoveryReviewItem item)
        {
            // Pending readiness cannot be reported as complete when final
            // journal observations have been interrupted.
            if(item.Status==ServiceRecoveryReviewStatus.FinalizeReviewable||
                item.Status==ServiceRecoveryReviewStatus.ReverseReviewable||
                item.Status==ServiceRecoveryReviewStatus.NoRecord)item.Status=ServiceRecoveryReviewStatus.Cancelled;
        }
        private static string BoundError(Exception error)
        {
            string message=error.GetBaseException().Message;
            if(String.IsNullOrWhiteSpace(message))return error.GetType().Name;
            return message.Length>1024?message.Substring(0,1024):message;
        }
        private static void SetJournalFailure(ServiceRecoveryReviewItem item,string error)
        {
            item.Status=ServiceRecoveryReviewStatus.JournalUnavailable;item.Detail=error;
        }
        private static bool Interlocked(ServiceRecoveryReviewItem item)
        {
            if(item.OtherJournalPresent){item.Status=ServiceRecoveryReviewStatus.Interlocked;return true;}
            if(item.OtherJournalUnavailable){item.Status=ServiceRecoveryReviewStatus.InterlockUnavailable;return true;}
            return false;
        }

        private static void ReviewStartup(ServiceRecoveryReviewItem item,JournalRead<ServiceBackup> read,
            JournalRead<ServiceRuntimeBackup> other,IServiceBackend backend,string name,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            item.OtherJournalPresent=other.Record!=null;item.OtherJournalUnavailable=!other.Available;
            if(!read.Available){SetJournalFailure(item,read.Error);return;}
            var backup=read.Record;
            if(backup==null){item.Status=ServiceRecoveryReviewStatus.NoRecord;return;}
            item.RecordPresent=true;item.BackupId=backup.Id;item.CreatedUtc=backup.CreatedUtc;
            item.JournalVersion=backup.Version;item.VerifiedTarget=backup.VerifiedTarget;item.RestorePending=backup.RestorePending;
            item.OriginalMode=backup.Original.Mode;item.TargetMode=backup.Target;item.OriginalDelayed=backup.Original.Delayed;
            try{
                // Only query configuration and dependent relationships.
                using(var service=backend.Open(name,false)){
                    var current=service.Read();
                    cancellation.ThrowIfCancellationRequested();
                    if(current==null){item.Status=ServiceRecoveryReviewStatus.ObservationUnavailable;return;}
                    item.ObservedMode=current.Mode;item.ObservedDelayed=current.Delayed;
                    item.ConfigurationDifferences=Differences(backup.Original,current,backup.Target);
                    item.ObservedRecoveryStatus=backup.RecoveryStatus(current);
                    if(item.ObservedRecoveryStatus=="Conflict"){item.Status=ServiceRecoveryReviewStatus.Conflict;return;}
                    if(item.ObservedRecoveryStatus=="Unverified"){item.Status=ServiceRecoveryReviewStatus.Unverified;return;}
                    if(Interlocked(item))return;
                    if(item.ObservedRecoveryStatus=="Original"){
                        item.Status=backup.Original.Matches(service.Read())?
                            ServiceRecoveryReviewStatus.FinalizeReviewable:ServiceRecoveryReviewStatus.ChangedDuringReview;
                        return;
                    }
                    if(item.ObservedRecoveryStatus=="Changed"){
                        try{
                            ServiceManager.CheckCurrent(service,current,backup.Original.Mode);
                            item.Status=ServiceRecoveryReviewStatus.ReverseReviewable;
                        }catch(InvalidOperationException error){
                            item.Status=ServiceRecoveryReviewStatus.Blocked;item.Detail=BoundError(error);
                        }
                        return;
                    }
                    item.Status=ServiceRecoveryReviewStatus.ObservationUnavailable;
                }
            }catch(Exception error){
                cancellation.ThrowIfCancellationRequested();
                item.Status=ServiceRecoveryReviewStatus.ObservationUnavailable;item.Detail=BoundError(error);
            }
        }

        private static void ReviewRuntime(ServiceRecoveryReviewItem item,JournalRead<ServiceRuntimeBackup> read,
            JournalRead<ServiceBackup> other,IServiceRuntimeBackend backend,string name,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            item.OtherJournalPresent=other.Record!=null;item.OtherJournalUnavailable=!other.Available;
            if(!read.Available){SetJournalFailure(item,read.Error);return;}
            var backup=read.Record;
            if(backup==null){item.Status=ServiceRecoveryReviewStatus.NoRecord;return;}
            item.RecordPresent=true;item.BackupId=backup.Id;item.CreatedUtc=backup.CreatedUtc;
            item.JournalVersion=backup.Version;item.VerifiedTarget=backup.VerifiedTarget!=null;item.RestorePending=backup.RestorePending;
            item.OriginalMode=backup.Configuration.Mode;item.OriginalDelayed=backup.Configuration.Delayed;
            item.OriginalState=backup.Original.State;item.TargetState=backup.Target;
            try{
                // Runtime graph readiness uses the same read-only query path
                // as the mutation preflight, before any writable service open.
                using(var service=backend.OpenRuntime(name,false)){
                    var current=service.Read();
                    var observed=service.Observe();
                    cancellation.ThrowIfCancellationRequested();
                    if(current!=null){
                        item.ObservedMode=current.Mode;item.ObservedDelayed=current.Delayed;
                        item.ConfigurationDifferences=Differences(backup.Configuration,current,null);
                    }
                    if(observed!=null)item.ObservedState=observed.State;
                    if(current==null||observed==null){item.Status=ServiceRecoveryReviewStatus.ObservationUnavailable;return;}
                    item.RunningIdentityDiffersOrUnavailable=ServiceRuntimeManager.OwnProcess(current)&&backup.Target==ServiceRuntimeState.Running&&
                        backup.VerifiedTarget!=null&&observed.State==ServiceRuntimeState.Running&&
                        !backup.VerifiedTarget.SameRunningInstance(observed);
                    item.ObservedRecoveryStatus=ServiceRuntimeManager.RecoveryStatus(backup,current,observed);
                    if(item.ObservedRecoveryStatus=="Conflict"){item.Status=ServiceRecoveryReviewStatus.Conflict;return;}
                    if(item.ObservedRecoveryStatus=="Unverified"){item.Status=ServiceRecoveryReviewStatus.Unverified;return;}
                    if(item.ObservedRecoveryStatus=="Pending"){item.Status=ServiceRecoveryReviewStatus.Pending;return;}
                    if(item.ObservedRecoveryStatus=="Unavailable"){
                        item.Status=ServiceRecoveryReviewStatus.Blocked;
                        item.Detail="Shared-process runtime recovery requires manual review; a host process identity cannot verify the individual service instance.";
                        return;
                    }
                    if(Interlocked(item))return;
                    if(item.ObservedRecoveryStatus=="Original"){
                        var confirmedConfiguration=service.Read();
                        var confirmation=service.Observe();
                        item.Status=backup.Configuration.Matches(confirmedConfiguration)&&confirmation!=null&&confirmation.State==backup.Original.State?
                            ServiceRecoveryReviewStatus.FinalizeReviewable:ServiceRecoveryReviewStatus.ChangedDuringReview;
                        return;
                    }
                    if(item.ObservedRecoveryStatus=="Changed"){
                        try{
                            ServiceRuntimeManager.CheckReady(backend,service,current,observed,cancellation);
                            item.Status=ServiceRecoveryReviewStatus.ReverseReviewable;
                        }catch(InvalidOperationException error){
                            item.Status=ServiceRecoveryReviewStatus.Blocked;item.Detail=BoundError(error);
                        }
                        return;
                    }
                    item.Status=ServiceRecoveryReviewStatus.ObservationUnavailable;
                }
            }catch(Exception error){
                cancellation.ThrowIfCancellationRequested();
                item.Status=ServiceRecoveryReviewStatus.ObservationUnavailable;item.Detail=BoundError(error);
            }
        }

        private static string[] Differences(ServiceSnapshot recorded,ServiceSnapshot current,ServiceStartupMode? alternativeMode)
        {
            var differences=new List<string>();
            if(recorded.Name!=current.Name)differences.Add("Name");
            if(recorded.DisplayName!=current.DisplayName)differences.Add("DisplayName");
            if(recorded.BinaryPath!=current.BinaryPath)differences.Add("BinaryPath");
            if(recorded.Account!=current.Account)differences.Add("Account");
            if(recorded.LoadGroup!=current.LoadGroup)differences.Add("LoadGroup");
            if(recorded.ServiceType!=current.ServiceType)differences.Add("ServiceType");
            if(recorded.ErrorControl!=current.ErrorControl)differences.Add("ErrorControl");
            if(recorded.Tag!=current.Tag)differences.Add("Tag");
            if(recorded.Dependencies==null||current.Dependencies==null||
                !recorded.Dependencies.SequenceEqual(current.Dependencies,StringComparer.Ordinal))
                differences.Add("Dependencies");
            if(recorded.Mode!=current.Mode&&(!alternativeMode.HasValue||alternativeMode.Value!=current.Mode))
                differences.Add("StartupMode");
            if(recorded.Delayed!=current.Delayed)differences.Add("Delayed");
            return differences.ToArray();
        }

        private static string T(bool en,string ru,string english){return en?english:ru;}
        public static string StatusLabel(ServiceRecoveryReviewStatus status,bool en)
        {
            switch(status){
                case ServiceRecoveryReviewStatus.NoRecord:return T(en,"Записи нет","No recovery record");
                case ServiceRecoveryReviewStatus.FinalizeReviewable:return T(en,"Условия завершения наблюдаются","Finalization conditions observed");
                case ServiceRecoveryReviewStatus.ReverseReviewable:return T(en,"Условия отката наблюдаются","Reverse conditions observed");
                case ServiceRecoveryReviewStatus.Unverified:return T(en,"Состояние восстановления не подтверждено","Recovery state unverified");
                case ServiceRecoveryReviewStatus.Conflict:return T(en,"Конфликт конфигурации или состояния","Configuration or state conflict");
                case ServiceRecoveryReviewStatus.Pending:return T(en,"Переход состояния ожидается","Service transition pending");
                case ServiceRecoveryReviewStatus.Interlocked:return T(en,"Блокировка другим журналом","Blocked by other recovery journal");
                case ServiceRecoveryReviewStatus.InterlockUnavailable:return T(en,"Другой журнал недоступен для проверки","Other recovery journal unavailable");
                case ServiceRecoveryReviewStatus.Blocked:return T(en,"Условия отката не выполнены","Reverse prerequisites blocked");
                case ServiceRecoveryReviewStatus.JournalUnavailable:return T(en,"Журнал недоступен","Journal unavailable");
                case ServiceRecoveryReviewStatus.ObservationUnavailable:return T(en,"Текущее наблюдение недоступно","Current observation unavailable");
                case ServiceRecoveryReviewStatus.ChangedDuringReview:return T(en,"Запись или состояние изменились при проверке","Journal or state changed during review");
                default:return T(en,"Проверка отменена","Review canceled");
            }
        }
        private static string Mode(ServiceStartupMode? mode,bool? delayed,bool en)
        {
            switch(mode){
                case ServiceStartupMode.Automatic:return delayed==true?T(en,"Автоматически (отложенный)","Automatic (delayed)"):T(en,"Автоматически","Automatic");
                case ServiceStartupMode.Manual:return T(en,"Вручную","Manual");
                case ServiceStartupMode.Disabled:return T(en,"Отключена","Disabled");
                case ServiceStartupMode.Boot:return T(en,"Загрузочная","Boot");
                case ServiceStartupMode.System:return T(en,"Системная","System");
                default:return T(en,"Недоступно","Unavailable");
            }
        }
        private static string State(ServiceRuntimeState? state,bool en)
        {
            switch(state){
                case ServiceRuntimeState.Running:return T(en,"Выполняется","Running");
                case ServiceRuntimeState.Stopped:return T(en,"Остановлена","Stopped");
                case ServiceRuntimeState.Paused:return T(en,"Приостановлена","Paused");
                case ServiceRuntimeState.StartPending:return T(en,"Запускается","Starting");
                case ServiceRuntimeState.StopPending:return T(en,"Останавливается","Stopping");
                case ServiceRuntimeState.PausePending:return T(en,"Приостанавливается","Pausing");
                case ServiceRuntimeState.ContinuePending:return T(en,"Возобновляется","Resuming");
                default:return T(en,"Недоступно","Unavailable");
            }
        }
        private static string Observation(string status,bool en)
        {
            switch(status){
                case "Original":return T(en,"Исходное состояние","Original");
                case "Changed":return T(en,"Подтверждённое целевое состояние","Verified target");
                case "Unverified":return T(en,"Неподтверждённое состояние","Unverified");
                case "Conflict":return T(en,"Конфликт","Conflict");
                case "Pending":return T(en,"Переход состояния","Pending");
                default:return T(en,"Недоступно","Unavailable");
            }
        }
        private static string Field(string field,bool en)
        {
            switch(field){
                case "Name":return T(en,"Имя службы","Service name");
                case "DisplayName":return T(en,"Отображаемое имя","Display name");
                case "BinaryPath":return T(en,"Путь к исполняемому файлу","Binary path");
                case "Account":return T(en,"Учётная запись","Service account");
                case "LoadGroup":return T(en,"Группа загрузки","Load-order group");
                case "ServiceType":return T(en,"Тип службы","Service type");
                case "ErrorControl":return T(en,"Управление ошибками","Error control");
                case "Tag":return T(en,"Тег загрузки","Load tag");
                case "Dependencies":return T(en,"Зависимости","Dependencies");
                case "StartupMode":return T(en,"Тип запуска","Startup mode");
                case "Delayed":return T(en,"Признак отложенного запуска","Delayed start flag");
                default:return field;
            }
        }
        public static string Report(ServiceRecoveryReviewResult result,bool en)
        {
            if(result==null)throw new ArgumentNullException("result");
            var report=new StringBuilder();
            report.AppendLine(T(en,"Проверка готовности восстановления","Recovery readiness review")+" — "+result.ServiceName);
            report.AppendLine(T(en,"Наблюдение (UTC): ","Observed (UTC): ")+result.ObservedUtc.ToString("u",CultureInfo.InvariantCulture));
            report.AppendLine(T(en,"Проверены доступные записи и текущие сведения Windows в режиме чтения. Для восстановления требуется отдельное подтверждение и повторная проверка перед изменением.",
                "Available records and current Windows information were checked read-only. Recovery requires separate approval and a fresh preflight before any change."));
            report.AppendLine(result.AdministratorSession?
                T(en,"Текущая сессия администратора. Права записи проверяются при выполнении.","Administrator session. Write access is checked during execution."):
                T(en,"Для выполнения восстановления нужна повышенная сессия администратора.","Executing recovery requires an elevated administrator session."));
            if(result.Cancelled)report.AppendLine(T(en,"Проверка отменена; полученные наблюдения частичны.","Review canceled; observations are partial."));
            AppendItem(report,result.Startup,en);
            AppendItem(report,result.Runtime,en);
            return report.ToString();
        }
        private static void AppendItem(StringBuilder report,ServiceRecoveryReviewItem item,bool en)
        {
            report.AppendLine();
            report.AppendLine(item.Kind==ServiceRecoveryReviewKind.StartupMode?
                T(en,"=== Журнал типа запуска ===","=== Startup-mode journal ==="):
                T(en,"=== Журнал состояния службы ===","=== Runtime-state journal ==="));
            report.AppendLine(StatusLabel(item.Status,en));
            if(item.RecordPresent){
                report.AppendLine(T(en,"Идентификатор записи: ","Record ID: ")+item.BackupId);
                report.AppendLine(T(en,"Версия журнала: ","Journal version: ")+item.JournalVersion);
                report.AppendLine(T(en,"Создано (UTC): ","Created (UTC): ")+(item.CreatedUtc.HasValue?
                    item.CreatedUtc.Value.ToString("u",CultureInfo.InvariantCulture):T(en,"Недоступно","Unavailable")));
                report.AppendLine(T(en,"Подтверждение целевого состояния: ","Verified target marker: ")+
                    (item.VerifiedTarget?T(en,"Есть","Present"):T(en,"Отсутствует","Absent"))+" · "+
                    T(en,"Записанный запрос отката: ","Reverse intent: ")+
                    (item.RestorePending?T(en,"Ожидается завершение","Pending"):T(en,"Отсутствует","Absent")));
                if(item.Kind==ServiceRecoveryReviewKind.StartupMode){
                    report.AppendLine(T(en,"Исходный тип запуска: ","Original startup mode: ")+Mode(item.OriginalMode,item.OriginalDelayed,en));
                    report.AppendLine(T(en,"Целевой тип запуска: ","Target startup mode: ")+Mode(item.TargetMode,item.OriginalDelayed,en));
                }else{
                    report.AppendLine(T(en,"Исходное состояние: ","Original runtime state: ")+State(item.OriginalState,en));
                    report.AppendLine(T(en,"Целевое состояние: ","Target runtime state: ")+State(item.TargetState,en));
                    report.AppendLine(T(en,"Текущее состояние: ","Observed runtime state: ")+State(item.ObservedState,en));
                    report.AppendLine(T(en,"Сохранённый тип запуска: ","Recorded startup mode: ")+Mode(item.OriginalMode,item.OriginalDelayed,en));
                }
                report.AppendLine(T(en,"Текущий тип запуска: ","Observed startup mode: ")+Mode(item.ObservedMode,item.ObservedDelayed,en));
                report.AppendLine(T(en,"Наблюдение журнала: ","Journal observation: ")+Observation(item.ObservedRecoveryStatus,en));
                if(item.ConfigurationDifferences.Length>0)
                    report.AppendLine(T(en,"Различающиеся поля конфигурации: ","Differing configuration fields: ")+
                        String.Join(", ",item.ConfigurationDifferences.Select(field=>Field(field,en))));
                if(item.RunningIdentityDiffersOrUnavailable)
                    report.AppendLine(T(en,"Подтверждённый идентификатор работающего процесса отличается или недоступен.",
                        "Verified running process identity differs or is unavailable."));
            }
            if(item.OtherJournalPresent)report.AppendLine(T(en,"В другом журнале есть запись восстановления этой службы.",
                "The other journal has a recovery record for this service."));
            if(item.OtherJournalUnavailable)report.AppendLine(T(en,"Другой журнал не удалось прочитать.",
                "The other recovery journal could not be read."));
            if(item.JournalChangedDuringReview)report.AppendLine(T(en,"Журналы изменились или стали недоступны при повторном чтении. Обновите список.",
                "A journal changed or became unavailable during the second read. Refresh the list."));
            if(item.Status==ServiceRecoveryReviewStatus.Unverified)
                report.AppendLine(T(en,"Восстановите исходное состояние через оснастку «Службы» Windows, затем обновите список для завершения журнала.",
                    "Restore the original configuration or state through Windows Services, then refresh to finalize the journal."));
            if(!String.IsNullOrEmpty(item.Detail))report.AppendLine(item.Detail);
        }
    }
}
