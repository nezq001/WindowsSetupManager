using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Wsm
{
    public enum RecoveryModule { Profiles, Drivers, Startup, Services, StorageCleanup }
    public enum RecoveryStatus { Recorded, Completed, Candidate, RollbackReview, FinalizeReview, ArchiveReview, Conflict, Unresolved, Unavailable }

    public sealed class RecoveryText
    {
        public string Russian {get;private set;}
        public string English {get;private set;}
        internal RecoveryText(string ru,string en){Russian=ru;English=en;}
        public string Get(bool en){return en?English:Russian;}
    }

    public sealed class RecoveryOverviewItem
    {
        public RecoveryStatus Status {get;internal set;}
        public bool Recorded {get;internal set;}
        public string Identifier {get;internal set;}
        public DateTime? RecordedUtc {get;internal set;}
        public RecoveryText Title {get;internal set;}
        public RecoveryText ReportTitle {get;internal set;}
        public RecoveryText Observation {get;internal set;}
        public RecoveryText Detail {get;internal set;}
        internal string[] LocalPaths=new string[0];
    }

    public sealed class RecoveryOverviewSection
    {
        public RecoveryModule Module {get;internal set;}
        public DateTime CheckedUtc {get;internal set;}
        public RecoveryOverviewItem[] Items {get;internal set;}
        public RecoveryText[] Issues {get;internal set;}
        public RecoveryText Note {get;internal set;}
    }

    public sealed class RecoveryOverviewSnapshot
    {
        public DateTime CapturedUtc {get;internal set;}
        public RecoveryOverviewSection[] Sections {get;internal set;}
    }

    internal sealed class RecoveryOverviewProviders
    {
        internal Func<string[]> ProfileKeys;
        internal Func<string> ProfileHistory;
        internal Func<DriverJournalRecord[]> Drivers;
        internal Func<StartupEntry[]> Startup;
        internal Func<CancellationToken,StartupFolderSnapshot> StartupFolder;
        internal Func<CancellationToken,ServiceEntry[]> Services;
        internal Func<StorageCleanupHistoryItem[]> Storage;
    }

    public static class RecoveryOverview
    {
        private static RecoveryText T(string ru,string en){return new RecoveryText(ru,en);}
        private static RecoveryText Same(string value){return T(value,value);}

        public static string ModuleLabel(RecoveryModule module,bool en)
        {
            switch(module){
                case RecoveryModule.Profiles:return T("Профили и настройки","Profiles and settings").Get(en);
                case RecoveryModule.Drivers:return T("Драйверы","Drivers").Get(en);
                case RecoveryModule.Startup:return T("Автозагрузка","Startup").Get(en);
                case RecoveryModule.Services:return T("Службы","Services").Get(en);
                case RecoveryModule.StorageCleanup:return T("Очистка накопителей","Storage cleanup").Get(en);
                default:throw new ArgumentOutOfRangeException("module");
            }
        }
        public static string StatusLabel(RecoveryStatus status,bool en)
        {
            switch(status){
                case RecoveryStatus.Recorded:return T("Записано в журнале","Recorded").Get(en);
                case RecoveryStatus.Completed:return T("Завершено по журналу","Completed in journal").Get(en);
                case RecoveryStatus.Candidate:return T("Кандидат для отката","Rollback candidate").Get(en);
                case RecoveryStatus.RollbackReview:return T("Доступна проверка перед откатом","Rollback review available").Get(en);
                case RecoveryStatus.FinalizeReview:return T("Доступна проверка завершения","Finalization review available").Get(en);
                case RecoveryStatus.ArchiveReview:return T("Доступна проверка архива","Archive review available").Get(en);
                case RecoveryStatus.Conflict:return T("Конфликт","Conflict").Get(en);
                case RecoveryStatus.Unresolved:return T("Требуется проверка","Needs review").Get(en);
                case RecoveryStatus.Unavailable:return T("Недоступно","Unavailable").Get(en);
                default:throw new ArgumentOutOfRangeException("status");
            }
        }
        public static RecoveryOverviewSnapshot Read(CancellationToken cancellation)
        {
            return Read(new RecoveryOverviewProviders{
                ProfileKeys=ProfileEngine.UndoableKeys,ProfileHistory=()=>ProfileEngine.History(true),
                Drivers=DriverJournal.Records,Startup=StartupManager.List,StartupFolder=StartupFolderManager.List,Services=ServiceManager.List,
                Storage=()=>StorageCleanup.History(cancellation)
            },cancellation);
        }
        internal static RecoveryOverviewSnapshot Read(RecoveryOverviewProviders source,CancellationToken cancellation)
        {
            var sections=new List<RecoveryOverviewSection>();
            sections.Add(ReadProfiles(source,cancellation));
            sections.Add(ReadSection(RecoveryModule.Drivers,()=>Drivers(source.Drivers(),cancellation),cancellation));
            sections.Add(ReadStartupSources(source,cancellation));
            sections.Add(ReadSection(RecoveryModule.Services,()=>Services(source.Services(cancellation),cancellation),cancellation));
            sections.Add(ReadSection(RecoveryModule.StorageCleanup,()=>Storage(source.Storage(),cancellation),cancellation));
            cancellation.ThrowIfCancellationRequested();
            return new RecoveryOverviewSnapshot{CapturedUtc=DateTime.UtcNow,Sections=sections.ToArray()};
        }

        private static RecoveryOverviewSection ReadSection(RecoveryModule module,Func<RecoveryOverviewItem[]> read,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var section=new RecoveryOverviewSection{Module=module,Items=new RecoveryOverviewItem[0],
                Issues=new RecoveryText[0],Note=SectionNote(module)};
            try{
                section.Items=read();
                if(section.Items==null)throw new InvalidDataException("Recovery provider returned no result.");
            }catch(Exception error){
                cancellation.ThrowIfCancellationRequested();
                section.Items=new RecoveryOverviewItem[0];
                section.Issues=new[]{Failure(error,T("Журнал или текущая проверка","Journal or current observation"))};
            }
            cancellation.ThrowIfCancellationRequested();
            section.CheckedUtc=DateTime.UtcNow;
            return section;
        }
        private static RecoveryOverviewSection ReadProfiles(RecoveryOverviewProviders source,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var items=new List<RecoveryOverviewItem>();
            var issues=new List<RecoveryText>();
            try{
                string history=source.ProfileHistory();
                if(String.IsNullOrEmpty(history))throw new InvalidDataException("Profile history is unavailable.");
                // History is a formatted transcript. Keep only its presence here:
                // the existing profile-history section displays the complete log.
                if(history!="No changes recorded.")
                    items.Add(Item(RecoveryStatus.Recorded,false,null,T("История профилей","Profile history"),
                        T("История профилей","Profile history"),T("Доступны сохранённые записи","Journal records present"),
                        T("История операций показана в разделе отката профилей. Здесь перечислены кандидаты последней незавершённой операции.",
                          "Transaction history is shown in the profile recovery section. Candidates from the latest unfinished transaction appear here.")));
            }catch(Exception error){
                cancellation.ThrowIfCancellationRequested();
                issues.Add(Failure(error,T("История профилей","Profile history")));
            }
            cancellation.ThrowIfCancellationRequested();
            try{
                string[] keys=source.ProfileKeys();
                if(keys==null)throw new InvalidDataException("Profile candidates unavailable.");
                foreach(string key in keys.Distinct(StringComparer.Ordinal)){
                    cancellation.ThrowIfCancellationRequested();
                    if(!ProfileEngine.Keys.Contains(key))throw new InvalidDataException("Unknown profile setting.");
                    RecoveryText title=T(ProfileEngine.Label(key,false),ProfileEngine.Label(key,true));
                    items.Add(Item(RecoveryStatus.Candidate,true,key,title,title,T("Сохранён исходный параметр","Original setting recorded"),
                        T("Профиль содержит этот параметр как кандидат для восстановления. Текущее значение и возможные внешние изменения проверяются при откате.",
                          "The profile journal lists this setting as a recovery candidate. Its current value and possible external changes are checked during undo.")));
                }
            }catch(Exception error){
                cancellation.ThrowIfCancellationRequested();
                issues.Add(Failure(error,T("Кандидаты для отката профилей","Profile rollback candidates")));
            }
            cancellation.ThrowIfCancellationRequested();
            return new RecoveryOverviewSection{Module=RecoveryModule.Profiles,CheckedUtc=DateTime.UtcNow,Items=items.ToArray(),
                Issues=issues.ToArray(),Note=SectionNote(RecoveryModule.Profiles)};
        }

        private static RecoveryOverviewSection ReadStartupSources(RecoveryOverviewProviders source,CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var items=new List<RecoveryOverviewItem>();
            var issues=new List<RecoveryText>();
            try { items.AddRange(Startup(source.Startup(),cancellation)); }
            catch(Exception error){
                cancellation.ThrowIfCancellationRequested();
                issues.Add(Failure(error,T("Журнал регистраций Run","Run registration journal")));
            }
            if(source.StartupFolder!=null){
                try{
                    var folder=source.StartupFolder(cancellation);
                    if(folder==null||folder.Entries==null)throw new InvalidDataException("Startup folder recovery records unavailable.");
                    items.AddRange(StartupFolder(folder,cancellation));
                    if(!folder.IsAvailable||folder.IsLimited||folder.Entries.Any(entry=>entry!=null&&entry.State==StartupFolderState.Unavailable&&
                        !entry.JournalVerified&&!String.IsNullOrEmpty(entry.BackupPath)))
                        issues.Add(T("Сведения папки автозагрузки недоступны или неполны.","Startup folder recovery observation is unavailable or partial."));
                }catch(Exception error){
                    cancellation.ThrowIfCancellationRequested();
                    issues.Add(Failure(error,T("Журнал папки автозагрузки","Startup folder journal")));
                }
            }
            cancellation.ThrowIfCancellationRequested();
            return new RecoveryOverviewSection{Module=RecoveryModule.Startup,CheckedUtc=DateTime.UtcNow,Items=items.ToArray(),
                Issues=issues.ToArray(),Note=SectionNote(RecoveryModule.Startup)};
        }
        private static RecoveryText Failure(Exception error,RecoveryText source)
        {
            var failure=error.GetBaseException();
            var reason=failure is UnauthorizedAccessException?T("нет доступа","access denied"):
                failure is InvalidDataException?T("недействительные данные журнала","invalid journal data"):
                failure is IOException?T("ошибка чтения или занятый журнал","read error or journal busy"):
                failure is InvalidOperationException?T("проверка сейчас недоступна","observation currently unavailable"):
                T("ошибка источника","provider error");
            // Raw exception messages may contain filenames, commands or other local data.
            return T(source.Russian+": "+reason.Russian+".",source.English+": "+reason.English+".");
        }
        private static RecoveryText SectionNote(RecoveryModule module)
        {
            switch(module){
                case RecoveryModule.Profiles:
                    return T("Кандидаты относятся к последней незавершённой операции. Используйте существующие кнопки отката профилей и отдельных параметров.",
                        "Candidates belong to the latest unfinished transaction. Use the existing profile and individual-setting undo controls.");
                case RecoveryModule.Drivers:
                    return T("Откат проверяет устройство и исходный пакет повторно. Изменения требуют установленного защищённого помощника; может потребоваться перезагрузка.",
                        "Driver rollback rechecks the device and original package. Changes require the installed protected helper; a restart may be needed.");
                case RecoveryModule.Startup:
                    return T("Отображаются журналы регистраций Run и папки автозагрузки текущего пользователя. Откройте модуль автозагрузки для точной проверки записи.",
                        "Shows current-user Run registration and Startup folder journals. Open Startup to review the exact item.");
                case RecoveryModule.Services:
                    return T("Резервные копии служб проверяются перед откатом. Для изменений требуются права администратора; службы могут изменять состояние самостоятельно.",
                        "Service backups are rechecked before rollback. Changes require administrator access; services can change state independently.");
                case RecoveryModule.StorageCleanup:
                    return T("Отображаются записи, возвращённые журналом очистки. Проверка архива и оригинала перед восстановлением или удалением выполняется в модуле очистки; для изменений нужна обычная сессия пользователя.",
                        "Shows entries returned by cleanup history. The cleanup module checks the archive and original during restore or release review; changes require a normal user session.");
                default:throw new ArgumentOutOfRangeException("module");
            }
        }

        private static RecoveryOverviewItem Item(RecoveryStatus state,bool recorded,string id,RecoveryText title,RecoveryText reportTitle,
            RecoveryText observation,RecoveryText detail)
        {
            return new RecoveryOverviewItem{Status=state,Recorded=recorded,Identifier=id,Title=title,
                ReportTitle=reportTitle,Observation=observation,Detail=detail};
        }
        private static string Display(string raw,string fallback)
        {
            if(String.IsNullOrWhiteSpace(raw))return fallback;
            string title=new string(raw.Take(180).Select(c=>Char.IsControl(c)?' ':c).ToArray()).Trim();
            return title.Length==0?fallback:title;
        }
        private static string Id(string value)
        {
            Guid id;
            return Guid.TryParse(value,out id)&&id!=Guid.Empty?id.ToString("D"):null;
        }
        private static DateTime? Utc(string value)
        {
            DateTime stamp;
            return DateTime.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out stamp)
                ?(DateTime?)stamp:null;
        }
        private static DateTime? Utc(DateTime value)
        {
            if(value==default(DateTime))return null;
            return value.Kind==DateTimeKind.Unspecified?DateTime.SpecifyKind(value,DateTimeKind.Utc):value.ToUniversalTime();
        }
        private static string[] LocalPaths(params string[] paths)
        {
            // Only fully-qualified DOS drive paths from the journal, with no
            // alternate stream or control characters. No path is opened here.
            return paths.Where(path=>!String.IsNullOrEmpty(path)&&path.Length>=3&&path.Length<=32767&&
                ((path[0]>='A'&&path[0]<='Z')||(path[0]>='a'&&path[0]<='z'))&&path[1]==':'&&
                (path[2]=='\\'||path[2]=='/')&&path.IndexOf(':',2)<0&&!path.Any(Char.IsControl))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static RecoveryOverviewItem[] Drivers(DriverJournalRecord[] records,CancellationToken cancellation)
        {
            if(records==null)throw new InvalidDataException("Driver records unavailable.");
            var result=new List<RecoveryOverviewItem>();
            foreach(var row in records){
                cancellation.ThrowIfCancellationRequested();
                if(row==null||row.Selection==null){
                    result.Add(Item(RecoveryStatus.Unavailable,false,null,T("Запись драйвера","Driver entry"),T("Запись драйвера","Driver entry"),
                        T("Недействительные сведения","Invalid details"),T("Откройте журнал драйверов для проверки.","Open the driver journal for review.")));
                    continue;
                }
                RecoveryStatus state;
                switch(row.Status){
                    case "Drift":state=RecoveryStatus.Conflict;break;
                    case "Missing":case "Unavailable":state=RecoveryStatus.Unavailable;break;
                    case "PendingRestart":case "Uncertain":state=RecoveryStatus.Unresolved;break;
                    case "Superseded":case "InstallNotApplied":state=RecoveryStatus.Recorded;break;
                    case "RolledBack":case "RolledBackAfterRestart":state=RecoveryStatus.Completed;break;
                    case "Installed":case "InstalledAfterRestart":case "RollbackNotApplied":case "HealthUnknown":case "DeviceProblem":
                        state=row.RollbackAvailable?RecoveryStatus.RollbackReview:RecoveryStatus.Unresolved;break;
                    default:state=RecoveryStatus.Unavailable;break;
                }
                RecoveryText observation;
                try{observation=T(DriverJournal.Describe(row.Status,false),DriverJournal.Describe(row.Status,true));}
                catch(InvalidDataException){observation=T("Неизвестный результат проверки","Unknown observation result");}
                var item=Item(state,true,Id(row.Id.ToString("D")),
                    T(Display(row.Selection.Name,"Драйвер"),Display(row.Selection.Name,"Driver")),T("Операция с драйвером","Driver transaction"),observation,
                    row.BackupId.HasValue?T("У операции есть идентификатор резервной копии. Откройте «Драйверы» для проверки устройства, пакета и доступности копии.",
                        "The transaction has a backup identifier. Open Drivers to check the device, package and backup availability."):
                        T("Откройте «Драйверы» для проверки устройства и исходного пакета.",
                          "Open Drivers to review the device and original package."));
                item.RecordedUtc=Utc(row.CreatedUtc);
                if(row.BackupId.HasValue&&row.BackupId.Value!=Guid.Empty)
                    item.LocalPaths=LocalPaths(Path.Combine(DriverCenter.BackupRoot,row.BackupId.Value.ToString("N")));
                result.Add(item);
            }
            return result.ToArray();
        }

        private static RecoveryOverviewItem[] Startup(StartupEntry[] entries,CancellationToken cancellation)
        {
            if(entries==null)throw new InvalidDataException("Startup records unavailable.");
            var result=new List<RecoveryOverviewItem>();
            foreach(var entry in entries){
                cancellation.ThrowIfCancellationRequested();
                if(entry==null||!entry.BackupId.HasValue)continue;
                RecoveryStatus state;
                RecoveryText observation,detail;
                switch(entry.State){
                    case "Disabled":
                        state=entry.Supported?RecoveryStatus.RollbackReview:RecoveryStatus.Unavailable;
                        observation=T("Регистрация отключена; исходная запись сохранена","Registration disabled; original recorded");
                        detail=T("Откройте «Автозагрузка» для проверки сохранённой регистрации перед восстановлением.",
                            "Open Startup to review the saved registration before restoring.");break;
                    case "AlreadyRegistered":
                        state=entry.Supported?RecoveryStatus.FinalizeReview:RecoveryStatus.Unavailable;
                        observation=T("Исходная регистрация уже существует","Original registration already present");
                        detail=T("Проверьте запись в модуле автозагрузки и завершите восстановление.",
                            "Review the registration in Startup and finalize recovery.");break;
                    case "Conflict":
                        state=RecoveryStatus.Conflict;
                        observation=T("Существует отличающаяся регистрация","A different registration exists");
                        detail=T("Сравните текущую и сохранённую запись в модуле автозагрузки. Конфликт требует проверки.",
                            "Review the current and saved registration in Startup. The conflicting entry requires attention.");break;
                    default:
                        state=RecoveryStatus.Unavailable;
                        observation=T("Состояние регистрации недоступно","Registration state unavailable");
                        detail=T("Откройте модуль автозагрузки для проверки записи.","Open Startup to inspect the registration.");break;
                }
                result.Add(Item(state,true,Id(entry.BackupId.Value.ToString("D")),
                    T(Display(entry.Name,"Регистрация автозагрузки"),Display(entry.Name,"Startup registration")),
                    T("Регистрация автозагрузки","Startup registration"),observation,detail));
            }
            return result.ToArray();
        }

        private static RecoveryOverviewItem[] StartupFolder(StartupFolderSnapshot folder,CancellationToken cancellation)
        {
            var result=new List<RecoveryOverviewItem>();
            var verifiedIds=new HashSet<string>(folder.Entries.Where(entry=>entry!=null&&entry.JournalVerified)
                .Select(entry=>Id(entry.BackupId)).Where(id=>id!=null),StringComparer.OrdinalIgnoreCase);
            var orphanIds=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in folder.Entries){
                cancellation.ThrowIfCancellationRequested();
                if(entry==null)continue;
                string id=Id(entry.BackupId);
                if(id==null)continue;
                if(!entry.JournalVerified){
                    // Several orphan marker/holding files may share a GUID-like
                    // filename. They are evidence, rather than verified records.
                    if(entry.State==StartupFolderState.Unavailable&&!verifiedIds.Contains(id)&&orphanIds.Add(id))
                        result.Add(Item(RecoveryStatus.Unavailable,false,id,T("Метаданные папки автозагрузки","Startup folder metadata"),
                            T("Метаданные папки автозагрузки","Startup folder metadata"),T("Журнал не подтверждён","Journal unverified"),
                            T("Откройте автозагрузку для проверки недоступных записей.","Open Startup to review unavailable entries.")));
                    continue;
                }
                RecoveryStatus status;
                RecoveryText observation;
                switch(entry.State){
                    case StartupFolderState.Disabled:
                        status=entry.CanRestore?RecoveryStatus.RollbackReview:RecoveryStatus.Unavailable;
                        observation=T("Ярлык перемещён в защищённое хранилище","Shortcut held in protected storage");break;
                    case StartupFolderState.Prepared:
                        status=RecoveryStatus.Unresolved;
                        observation=T("Подготовленная запись отключения","Prepared disable record");break;
                    case StartupFolderState.RestorePending:
                        status=entry.CanRestore?RecoveryStatus.FinalizeReview:RecoveryStatus.Unresolved;
                        observation=T("Восстановление требует проверки","Restoration requires review");break;
                    case StartupFolderState.Restored:
                        status=RecoveryStatus.Completed;
                        observation=T("Ярлык восстановлен по журналу","Shortcut restored in journal");break;
                    case StartupFolderState.Conflict:
                        status=RecoveryStatus.Conflict;
                        observation=T("Конфликт исходного или сохранённого ярлыка","Original or held shortcut conflicts");break;
                    default:
                        status=RecoveryStatus.Unavailable;
                        observation=T("Сведения о ярлыке недоступны","Shortcut observation unavailable");break;
                }
                var item=Item(status,true,id,T(Display(entry.Name,"Ярлык папки автозагрузки"),Display(entry.Name,"Startup folder shortcut")),
                    T("Ярлык папки автозагрузки","Startup folder shortcut"),observation,
                    T("Откройте модуль «Автозагрузка» для проверки точного пути и состояния журнала.","Open Startup to review the exact path and journal state."));
                item.RecordedUtc=entry.RecordedUtc;
                item.LocalPaths=LocalPaths(entry.Path,entry.BackupPath);
                result.Add(item);
            }
            return result.ToArray();
        }

        private static RecoveryText Mode(ServiceSnapshot snapshot)
        {
            if(snapshot==null)return T("Неизвестно","Unknown");
            switch(snapshot.Mode){
                case ServiceStartupMode.Automatic:return snapshot.Delayed?T("Авто (отложенный)","Automatic (delayed)"):T("Автоматически","Automatic");
                case ServiceStartupMode.Manual:return T("Вручную","Manual");
                case ServiceStartupMode.Disabled:return T("Отключена","Disabled");
                case ServiceStartupMode.Boot:return T("Загрузочная","Boot");
                case ServiceStartupMode.System:return T("Системная","System");
                default:return T("Неизвестно","Unknown");
            }
        }
        private static RecoveryText Runtime(ServiceRuntimeObservation status)
        {
            if(status==null)return T("Неизвестно","Unknown");
            switch(status.State){
                case ServiceRuntimeState.Running:return T("Выполняется","Running");
                case ServiceRuntimeState.Stopped:return T("Остановлена","Stopped");
                case ServiceRuntimeState.StartPending:return T("Запускается","Starting");
                case ServiceRuntimeState.StopPending:return T("Останавливается","Stopping");
                case ServiceRuntimeState.Paused:return T("Приостановлена","Paused");
                case ServiceRuntimeState.PausePending:return T("Приостанавливается","Pausing");
                case ServiceRuntimeState.ContinuePending:return T("Возобновляется","Resuming");
                default:return T("Неизвестно","Unknown");
            }
        }
        private static RecoveryText ServiceTransition(RecoveryText original,RecoveryText target,RecoveryText observed)
        {
            return T("Исходное: "+original.Russian+" · Цель: "+target.Russian+" · Сейчас: "+observed.Russian,
                "Original: "+original.English+" · Target: "+target.English+" · Observed: "+observed.English);
        }
        private static RecoveryOverviewItem[] Services(ServiceEntry[] entries,CancellationToken cancellation)
        {
            if(entries==null)throw new InvalidDataException("Service records unavailable.");
            var result=new List<RecoveryOverviewItem>();
            foreach(var entry in entries){
                cancellation.ThrowIfCancellationRequested();
                if(entry==null||!ServiceManager.Optional(entry.Name))continue;
                if(entry.Backup!=null)result.Add(ServiceStartup(entry));
                if(entry.RuntimeBackup!=null)result.Add(ServiceRuntime(entry));
                if(entry.Error!=null&&entry.Backup==null&&entry.RuntimeBackup==null)
                    result.Add(Item(RecoveryStatus.Unavailable,false,null,Same(entry.Name),Same(entry.Name),
                        T("Сведения о службе или журнале недоступны","Service or journal information unavailable"),
                        T("Наличие резервной копии неизвестно. Откройте «Службы» для проверки.",
                          "Backup presence is unknown. Open Services to investigate.")));
            }
            return result.ToArray();
        }
        private static RecoveryOverviewItem ServiceStartup(ServiceEntry entry)
        {
            var backup=entry.Backup;
            var title=T(entry.Name+" · тип запуска",entry.Name+" · startup mode");
            RecoveryStatus state;
            RecoveryText detail;
            if(entry.Configuration!=null&&entry.BackupStatus=="Conflict"){
                state=RecoveryStatus.Conflict;
                detail=T("Настройки службы отличаются от сохранённой конфигурации. Требуется независимая проверка.",
                    "Service configuration differs from the saved configuration. Independent review is required.");
            }else if(entry.Configuration==null||!entry.Supported||entry.Error!=null){
                state=RecoveryStatus.Unavailable;
                detail=T("Настройки службы или журнал восстановления недоступны. Сохраните резервную копию и проверьте модуль служб.",
                    "Service configuration or a recovery journal could not be checked. Retain the backup and review Services.");
            }else if(entry.RuntimeBackup!=null){
                state=RecoveryStatus.Unresolved;
                detail=T("Сохранена также резервная копия состояния службы. Проверьте блокировку отката в модуле служб.",
                    "A runtime backup is also present. Review the recovery interlock in Services.");
            }else if(entry.BackupStatus=="Original"){
                state=RecoveryStatus.FinalizeReview;
                detail=T("Исходная конфигурация уже присутствует. Проверьте её и завершите восстановление в модуле служб.",
                    "Original configuration is already present. Review and finalize recovery in Services.");
            }else if(entry.BackupStatus=="Unverified"){
                state=RecoveryStatus.Unresolved;
                detail=backup.RestorePending?T("Предыдущее обратное изменение типа запуска не подтверждено. Проверьте исходный тип запуска в службах Windows и обновите сведения.",
                    "The previous reverse startup change was not confirmed. Review the original startup mode in Windows Services and refresh."):
                    T("Изменённый тип запуска не был подтверждён в журнале. Верните исходный тип запуска в службах Windows и обновите сведения.",
                        "The target startup mode was not recorded as verified. Restore the original startup mode in Windows Services and refresh.");
            }else if(entry.BackupStatus=="Changed"){
                bool disableBlocked=backup.Original.Mode==ServiceStartupMode.Disabled&&
                    (!String.IsNullOrEmpty(entry.Configuration.LoadGroup)||entry.Dependents==null||entry.Dependents.Length!=0);
                state=disableBlocked?RecoveryStatus.Unresolved:RecoveryStatus.RollbackReview;
                detail=disableBlocked?T("Для восстановления отключённого режима требуется проверка зависимостей и группы загрузки.",
                    "Restoring Disabled requires dependent-service and load-order group review."):
                    T("Откройте «Службы» для повторной проверки и восстановления исходного типа запуска.",
                      "Open Services to recheck and restore the original startup mode.");
            }else{
                state=RecoveryStatus.Unavailable;
                detail=T("Не удалось определить статус восстановления.","Recovery status is unavailable.");
            }
            var item=Item(state,true,Id(backup.Id),title,title,
                ServiceTransition(Mode(backup.Original),Mode(backup.Original.WithMode(backup.Target)),Mode(entry.Configuration)),detail);
            item.RecordedUtc=backup.CreatedUtc;
            return item;
        }
        private static RecoveryOverviewItem ServiceRuntime(ServiceEntry entry)
        {
            var backup=entry.RuntimeBackup;
            var title=T(entry.Name+" · состояние",entry.Name+" · runtime state");
            RecoveryStatus state;
            RecoveryText detail;
            if(entry.Configuration!=null&&(!backup.Configuration.Matches(entry.Configuration)||
                (entry.RuntimeObservation!=null&&entry.RuntimeBackupStatus=="Conflict"))){
                state=RecoveryStatus.Conflict;
                detail=T("Конфигурация, наблюдаемый процесс или состояние отличаются от записи. Требуется проверка.",
                    "Configuration, observed process or state differs from the record. Review is required.");
            }else if(entry.Configuration==null||entry.RuntimeObservation==null||!entry.Supported||entry.Error!=null){
                state=RecoveryStatus.Unavailable;
                detail=T("Конфигурация или текущее состояние службы недоступны. Сохраните резервную копию и проверьте модуль служб.",
                    "Service configuration or current state is unavailable. Retain the backup and review Services.");
            }else if(entry.Backup!=null){
                state=RecoveryStatus.Unresolved;
                detail=T("Сохранена также резервная копия типа запуска. Проверьте блокировку отката в модуле служб.",
                    "A startup-mode backup is also present. Review the recovery interlock in Services.");
            }else if(entry.RuntimeBackupStatus=="Original"){
                state=RecoveryStatus.FinalizeReview;
                detail=T("Исходное состояние уже наблюдается. Проверьте запись и завершите восстановление в модуле служб.",
                    "The original state is already observed. Review and finalize recovery in Services.");
            }else if(entry.RuntimeBackupStatus=="Unverified"){
                state=RecoveryStatus.Unresolved;
                detail=backup.RestorePending?T("Предыдущий обратный запрос службы не подтверждён. Проверьте исходное состояние в службах Windows и обновите сведения.",
                    "The previous reverse service request was not confirmed. Review the original state in Windows Services and refresh."):
                    T("Целевое состояние не подтверждено журналом. Восстановите исходное состояние через оснастку «Службы» Windows и обновите перечень.",
                        "The target state was not recorded as verified. Restore the original state in Windows Services and refresh.");
            }else if(entry.RuntimeBackupStatus=="Pending"){
                state=RecoveryStatus.Unresolved;
                detail=T("Служба меняет состояние. Дождитесь устойчивого состояния и обновите перечень.",
                    "The service is transitioning. Wait for a stable state and refresh.");
            }else if(entry.RuntimeBackupStatus=="Unavailable"&&!ServiceRuntimeManager.OwnProcess(entry.Configuration)){
                state=RecoveryStatus.Unavailable;
                detail=T("Запись относится к общей служебной группе. Исходное состояние можно проверить через Windows и явно завершить журнал после его восстановления.",
                    "The record belongs to a shared service host. Review the original state in Windows and explicitly finalize the journal after it has been restored.");
            }else if(entry.RuntimeBackupStatus=="Changed"){
                bool blocked=entry.RuntimeUnavailable!=null||entry.Dependents==null||entry.Dependents.Length!=0||
                    !String.IsNullOrEmpty(entry.Configuration.LoadGroup)||entry.Configuration.Mode==ServiceStartupMode.Disabled||
                    !ServiceRuntimeManager.Stable(entry.RuntimeObservation.State)||
                    (entry.RuntimeObservation.State==ServiceRuntimeState.Running&&
                        (!entry.RuntimeObservation.CanStop||!entry.RuntimeObservation.HasRunningIdentity));
                state=blocked?RecoveryStatus.Unresolved:RecoveryStatus.RollbackReview;
                detail=blocked?T("Условия восстановления состояния требуют проверки в модуле служб.",
                    "Runtime recovery prerequisites require review in Services."):
                    T("Откройте «Службы» для проверки текущего состояния и отката. Восстановление относится к состоянию запуска службы.",
                      "Open Services to recheck and restore the running or stopped state.");
            }else{
                state=RecoveryStatus.Unavailable;
                detail=T("Не удалось определить статус восстановления.","Recovery status is unavailable.");
            }
            var item=Item(state,true,Id(backup.Id),title,title,
                ServiceTransition(Runtime(backup.Original),Runtime(new ServiceRuntimeObservation{State=backup.Target}),Runtime(entry.RuntimeObservation)),detail);
            item.RecordedUtc=backup.CreatedUtc;
            return item;
        }

        private static RecoveryOverviewItem[] Storage(StorageCleanupHistoryItem[] entries,CancellationToken cancellation)
        {
            if(entries==null)throw new InvalidDataException("Storage history unavailable.");
            var result=new List<RecoveryOverviewItem>();
            foreach(var entry in entries){
                cancellation.ThrowIfCancellationRequested();
                if(entry==null)continue;
                RecoveryStatus state;
                RecoveryText observation,detail;
                if(entry.ArchiveVolumeUnavailable&&entry.State!="Released"){
                    state=RecoveryStatus.Unavailable;
                    observation=T("Том резервной копии недоступен","Backup volume unavailable");
                    detail=T("Подключите исходный том резервной копии и обновите сведения. Другой том не используется для восстановления.",
                        "Reconnect the original backup volume and refresh the history. Recovery requires the recorded volume.");
                }else if(entry.State=="Conflict"&&entry.ArchivePresent){
                    state=RecoveryStatus.Conflict;
                    observation=T("Конфликт исходного файла или архива","Original file or archive conflict");
                    detail=T("Проверьте исходный файл и резервную копию в очистке накопителей. Существующий файл сохраняется.",
                        "Review the original file and backup in Storage cleanup. Existing files are preserved.");
                }else if(entry.State=="BackupUnavailable"||(entry.State=="Conflict"&&!entry.ArchivePresent)){
                    state=RecoveryStatus.Unavailable;
                    observation=T("Архив недоступен","Archive unavailable");
                    detail=T("Проверьте состояние резервной копии в журнале очистки.","Review the backup in cleanup history.");
                }else if(entry.State=="SourceVolumeUnavailable"){
                    state=RecoveryStatus.Unavailable;
                    observation=T("Исходный том недоступен","Original volume unavailable");
                    detail=T("Подключите исходный том и обновите журнал. Резервная копия доступна для проверки.",
                        "Reconnect the original volume and refresh the history. The retained archive can still be verified.");
                }else if(entry.State=="MarkerUnavailable"||entry.State=="ParentUnavailable"){
                    state=RecoveryStatus.Unavailable;
                    observation=entry.State=="MarkerUnavailable"?T("Маркер операции недоступен","Operation marker unavailable"):
                        T("Исходная папка отсутствует","Original folder missing");
                    detail=T("Резервная копия сохранена для проверки. Откройте журнал очистки для просмотра состояния.",
                        "Retained recovery evidence is available for review. Inspect the cleanup history.");
                }else if(entry.State=="StagedRecord"){
                    state=RecoveryStatus.Unresolved;
                    observation=T("Незавершённая запись журнала","Unpublished staging record");
                    detail=T("Запись сохранена для ручной проверки. Завершённая операция не подтверждена.","The staging record is retained for manual review. A completed operation is unconfirmed.");
                }else if(entry.CanReviewRelease&&entry.ArchivePresent&&(entry.State=="Restored"||entry.State=="ReleasePending")){
                    state=RecoveryStatus.ArchiveReview;
                    observation=entry.State=="ReleasePending"?T("Восстановлен; есть незавершённое удаление архива","Restored; archive release pending"):
                        T("Файл восстановлен; архив присутствует","File restored; archive present");
                    detail=T("Проверка оригинала и архива для удаления резервной копии выполняется отдельно в модуле очистки.",
                        "Review the original and archive separately in Storage cleanup before releasing the backup.");
                }else if(entry.State=="RestorePending"&&entry.CanRestore&&entry.ArchivePresent){
                    state=RecoveryStatus.FinalizeReview;
                    observation=T("Исходный файл совпадает с копией; завершение не записано","Original matches backup; completion is unrecorded");
                    detail=T("Проверьте файл и архив и явно завершите восстановление в журнале очистки.",
                        "Verify the original and archive and explicitly finalize the restore in cleanup history.");
                }else if(entry.State=="RestoredOriginalMissing"){
                    state=RecoveryStatus.Unresolved;
                    observation=T("Восстановление записано; исходный файл сейчас отсутствует","Restore recorded; original currently absent");
                    detail=T("Архив сохранён для проверки; завершённый откат автоматически не повторяется.",
                        "The retained archive is available for verification; completed restore is not automatically repeated.");
                }else if(entry.CanRestore&&entry.ArchivePresent&&(entry.State=="Removed"||entry.State=="Uncertain"||entry.State=="BackupReady")){
                    state=RecoveryStatus.RollbackReview;
                    observation=entry.State=="Removed"?T("Файл удалён; архив присутствует","File removed; archive present"):
                        entry.State=="BackupReady"?T("Резервная копия создана","Backup prepared"):
                        T("Состояние операции требует проверки; архив присутствует","Operation uncertain; archive present");
                    detail=T("Откройте журнал очистки для проверки архива и исходного пути перед восстановлением.",
                        "Open cleanup history to review the archive and original path before restore.");
                }else if(entry.State=="Released"||entry.State=="Skipped"){
                    state=entry.State=="Released"?RecoveryStatus.Completed:RecoveryStatus.Recorded;
                    observation=entry.State=="Released"?T("Удаление восстановительного архива записано","Recovery archive release recorded"):
                        T("Пропуск операции записан","Skipped operation recorded");
                    detail=T("Сведения доступны в истории очистки.","Details are available in cleanup history.");
                }else{
                    state=RecoveryStatus.Unresolved;
                    observation=T("Состояние восстановления или архива требует проверки","Recovery or archive state needs review");
                    detail=String.IsNullOrEmpty(entry.SessionId)?T("Архив без подтверждённой записи сеанса. Сохраните архив для ручной проверки.",
                        "Archive has no confirmed session record. Retain it for manual review."):
                        T("Откройте историю очистки и проверьте оригинальный файл и резервную копию.",
                          "Open cleanup history and review the original file and backup.");
                }
                string filename=null;
                if(!String.IsNullOrEmpty(entry.Path)){
                    try{filename=Path.GetFileName(entry.Path);}
                    catch(ArgumentException){}
                }
                var item=Item(state,!String.IsNullOrEmpty(entry.SessionId),Id(entry.ItemId),
                    T(Display(filename,"Запись очистки"),Display(filename,"Cleanup entry")),T("Запись очистки","Cleanup entry"),
                    observation,detail);
                item.RecordedUtc=Utc(entry.CreatedUtc);
                item.LocalPaths=LocalPaths(entry.Path,entry.BackupPath);
                result.Add(item);
            }
            return result.ToArray();
        }

        public static string Report(RecoveryOverviewSnapshot snapshot,bool en,bool includeLocalPaths)
        {
            if(snapshot==null)throw new ArgumentNullException("snapshot");
            var report=new StringBuilder();
            report.AppendLine(T("Winquora — состояние журналов восстановления","Winquora — recovery journal status").Get(en));
            report.AppendLine(T("Сформировано (UTC): ","Captured (UTC): ").Get(en)+snapshot.CapturedUtc.ToUniversalTime().ToString("u",CultureInfo.InvariantCulture));
            report.AppendLine(T("Наблюдения источников сделаны отдельно. Перед выполнением восстановления соответствующий модуль проверяет текущее состояние.",
                "Module observations are taken separately. The corresponding module rechecks the current state before recovery.").Get(en));
            foreach(var section in snapshot.Sections){
                report.AppendLine();
                report.AppendLine("=== "+ModuleLabel(section.Module,en)+" ===");
                report.AppendLine(T("Проверено (UTC): ","Checked (UTC): ").Get(en)+section.CheckedUtc.ToUniversalTime().ToString("u",CultureInfo.InvariantCulture));
                report.AppendLine(section.Note.Get(en));
                foreach(var group in section.Items.Where(item=>item.Recorded).GroupBy(item=>item.Status).OrderBy(group=>group.Key))
                    report.AppendLine(StatusLabel(group.Key,en)+" · "+group.Count());
                foreach(var issue in section.Issues)report.AppendLine(StatusLabel(RecoveryStatus.Unavailable,en)+" · "+issue.Get(en));
                if(section.Items.Length==0&&section.Issues.Length==0)
                    report.AppendLine(T("Источник не вернул записей восстановления.","No recovery entries returned by the source.").Get(en));
                foreach(var item in section.Items){
                    report.AppendLine();
                    report.AppendLine(StatusLabel(item.Status,en)+" · "+item.ReportTitle.Get(en));
                    if(item.Identifier!=null)report.AppendLine(T("Идентификатор: ","Identifier: ").Get(en)+item.Identifier);
                    if(item.RecordedUtc.HasValue)report.AppendLine(T("Записано (UTC): ","Recorded (UTC): ").Get(en)+
                        item.RecordedUtc.Value.ToUniversalTime().ToString("u",CultureInfo.InvariantCulture));
                    report.AppendLine(item.Observation.Get(en));
                    report.AppendLine(item.Detail.Get(en));
                    if(includeLocalPaths)
                        foreach(string path in item.LocalPaths)report.AppendLine(T("Сохранённый локальный путь: ","Recorded local path: ").Get(en)+path);
                }
            }
            return report.ToString();
        }
    }
}
