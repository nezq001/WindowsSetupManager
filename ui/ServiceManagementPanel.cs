using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private string serviceQuery="";
        private int serviceFilter;
        private string selectedService="";
        private sealed class ServiceInventoryObservation
        {
            internal ServiceEntry[] Entries;
            internal DateTime CompletedUtc;
        }
        private Task<ServiceInventoryObservation> serviceRead;
        private CancellationTokenSource serviceReadCancellation;
        private CancellationTokenSource serviceRuntimeCancellation;

        private string ServiceMode(ServiceSnapshot snapshot)
        {
            if(snapshot==null)return T("Неизвестно","Unknown");
            switch(snapshot.Mode){
                case ServiceStartupMode.Automatic:return snapshot.Delayed?T("Автоматически (отложенный запуск)","Automatic (delayed)") : T("Автоматически","Automatic");
                case ServiceStartupMode.Manual:return T("Вручную","Manual");
                case ServiceStartupMode.Disabled:return T("Отключена","Disabled");
                case ServiceStartupMode.Boot:return T("Загрузочный","Boot");
                case ServiceStartupMode.System:return T("Системный","System");
                default:return snapshot.Mode.ToString();
            }
        }
        private string ServiceState(string state)
        {
            switch(state){
                case "Running":return T("Выполняется","Running");
                case "Stopped":return T("Остановлена","Stopped");
                case "Paused":return T("Приостановлена","Paused");
                case "Missing":return T("Отсутствует","Missing");
                case "StartPending":return T("Запускается","Starting");
                case "StopPending":return T("Останавливается","Stopping");
                case "PausePending":return T("Приостанавливается","Pausing");
                case "ContinuePending":return T("Возобновляется","Resuming");
                default:return state??T("Неизвестно","Unknown");
            }
        }
        private string ServiceListText(string[] names)
        {
            return names==null?T("Недоступно","Unavailable"):names.Length==0?T("Нет","None"):String.Join(", ",names);
        }
        private string ServiceBackupCreationTime(DateTime? utc)
        {
            return T("Создано (местное время): ","Created (local time): ")+
                (utc.HasValue?utc.Value.ToLocalTime().ToString("G"):T("Время недоступно (старый журнал)","Time unavailable (legacy journal)"));
        }
        private string ServiceDisableImpact(string name)
        {
            switch(name.ToUpperInvariant()){
                case "FAX":return T("Отправка и получение факсов средствами Windows могут стать недоступны.","Windows fax sending and receiving may become unavailable.");
                case "MAPSBROKER":return T("Приложения могут потерять доступ к загруженным картам.","Apps may lose access to downloaded maps.");
                case "RETAILDEMO":return T("Функции демонстрационного режима для розничной торговли могут стать недоступны.","Retail demonstration features may become unavailable.");
                case "WMPNETWORKSVC":return T("Общий доступ к медиатеке Windows Media Player на сетевых устройствах может перестать работать.","Windows Media Player library sharing with network devices may stop working.");
                case "XBLAUTHMANAGER":return T("Вход в Xbox и авторизация в играх и приложениях могут перестать работать.","Xbox sign-in and authorization in games and apps may fail.");
                case "XBLGAMESAVE":return T("Синхронизация сохранений игр через Xbox Live может перестать работать.","Xbox Live cloud game saves may stop syncing.");
                case "XBOXNETAPISVC":return T("Сетевые функции игр Xbox Live могут перестать работать.","Xbox Live networking features in games may stop working.");
                default:return null;
            }
        }
        private string ServiceRecommendation(string name)
        {
            if(ServiceDisableImpact(name)==null)return T("Сохранить текущий тип запуска. Изучите влияние службы в оснастке Windows.","Keep the current startup mode. Review this service in the Windows Services console.");
            bool xbox=name.StartsWith("Xbl",StringComparison.OrdinalIgnoreCase)||name.StartsWith("Xbox",StringComparison.OrdinalIgnoreCase);
            if(preset=="Gaming"&&xbox)return T("Игровой профиль: оставить службу доступной для игр Xbox и Microsoft Store.","Gaming profile: keep this service available for Xbox and Microsoft Store games.");
            if(preset=="Work"&&String.Equals(name,"Fax",StringComparison.OrdinalIgnoreCase))
                return T("Рабочий профиль: оставить доступной, если организация использует факсы Windows.","Work profile: keep available if your organization uses Windows fax.");
            string profile=String.IsNullOrEmpty(preset)?T("Пользовательский профиль","Custom profile"):PresetLabel(preset);
            return profile+" · "+T("Сохранить текущий тип запуска, если функция используется. Рассмотреть отключение только при отсутствии потребности в ней.",
                "Keep the current startup mode when the feature is in use. Consider disabling only if you do not need it.");
        }

        private async void RenderServiceManagementPanel()
        {
            serviceDependencyInventory=null;
            Heading(T("Службы Windows","Windows services"),T("Инвентаризация служб, изменение типа запуска, запуск и остановка отдельных дополнительных служб.","Inventory services and manage startup modes and runtime state for selected optional services."));
            var tools=new WrapPanel();
            body.Children.Add(tools);
            tools.Children.Add(Btn(T("Обновить список","Refresh list"),Render,true));
            tools.Children.Add(Btn(T("Открыть службы Windows","Open Windows Services"),delegate{
                try{Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory,"services.msc")){UseShellExecute=true});}
                catch(Exception error){MessageBox.Show(this,error.GetBaseException().Message,Title);}
            },false));
            bool elevated=ServiceManager.Administrator;
            body.Children.Add(Surface(Txt(
                elevated?T("Доступ администратора. Winquora сохраняет исходный тип запуска или состояние перед изменением. Запуск и остановка доступны, когда проверены зависимости и возможность восстановления.",
                           "Administrator access. Winquora saves the original startup mode or runtime state before changing it. Start and stop are available when dependencies and recovery conditions have been checked."):
                         T("Доступ только для чтения. Для изменений запустите установленную копию Winquora от имени администратора.",
                           "Read-only access. To make changes, launch the installed Winquora as administrator."),
                13,Muted,false)));
            var loading=Txt(T("Чтение служб Windows…","Reading Windows services…"),14,Muted,false);
            body.Children.Add(loading);
            int token=revision;
            if(serviceRead==null){
                serviceReadCancellation=new CancellationTokenSource();
                var source=serviceReadCancellation;
                serviceRead=Task.Run(()=>new ServiceInventoryObservation{
                    Entries=ServiceManager.List(source.Token),CompletedUtc=DateTime.UtcNow
                },source.Token);
            }
            var pendingRead=serviceRead;
            UpdateStatus();
            var cancellation=serviceReadCancellation;
            var cancel=Btn(T("Отмена чтения","Cancel scan"),delegate{
                if(!pendingRead.IsCompleted)cancellation.Cancel();
            },false);
            tools.Children.Add(cancel);
            try{
                var observed=await pendingRead;
                if(token!=revision||closed)return;
                body.Children.Remove(loading);
                serviceDependencyInventory=observed.Entries;serviceDependencyInventoryUtc=observed.CompletedUtc;
                ShowServiceInventory(observed.Entries,elevated);
            }catch(OperationCanceledException){
                if(token==revision&&!closed)loading.Text=T("Чтение отменено. Обновите список для повторного чтения.","Scan canceled. Refresh the list to read services again.");
            }catch(Exception error){
                if(token==revision&&!closed)loading.Text=error.GetBaseException().Message;
            }finally{
                tools.Children.Remove(cancel);
                if(serviceRead==pendingRead){
                    serviceRead=null;serviceReadCancellation=null;cancellation.Dispose();
                }
                if(!closed)UpdateStatus();
            }
        }

        private void ShowServiceInventory(ServiceEntry[] entries,bool elevated)
        {
            var controls=new WrapPanel();
            var search=new TextBox{Width=260,Text=serviceQuery,Background=Card,Foreground=Fg,BorderBrush=Line,Padding=Pad(9,7),Margin=new Thickness(0,0,12,8)};
            AutomationProperties.SetName(search,T("Поиск служб","Search services"));
            controls.Children.Add(search);
            var filters=new WrapPanel();controls.Children.Add(filters);
            var filterButtons=new System.Collections.Generic.List<Button>();
            Action refresh=null;
            string[] labels={T("Все службы","All services"),T("Дополнительные","Manageable"),T("Выполняются","Running"),T("Отключены","Disabled"),T("Резервные копии","Backups")};
            for(int i=0;i<labels.Length;i++){
                int selected=i;var button=Btn(labels[i],delegate{serviceFilter=selected;refresh();},i==serviceFilter);
                filterButtons.Add(button);filters.Children.Add(button);
            }
            body.Children.Add(Txt(T("Поиск по имени или отображаемому имени","Search by name or display name"),13,Muted,false));
            body.Children.Add(controls);
            var count=Txt("",13,Muted,false);body.Children.Add(count);
            var list=new ListBox{MaxHeight=330,MinHeight=72,Background=Card,Foreground=Fg,BorderBrush=Line,Margin=new Thickness(0,6,0,12)};
            AutomationProperties.SetName(list,T("Службы","Services"));
            var detail=new StackPanel();
            body.Children.Add(list);body.Children.Add(detail);
            list.SelectionChanged+=delegate{
                var item=list.SelectedItem as ListBoxItem;
                detail.Children.Clear();
                if(item==null)return;
                var entry=(ServiceEntry)item.Tag;
                selectedService=entry.Name;
                ShowServiceDetail(detail,entry,elevated);
            };
            refresh=delegate{
                string query=search.Text.Trim();
                serviceQuery=search.Text;
                for(int i=0;i<filterButtons.Count;i++){
                    bool active=i==serviceFilter;filterButtons[i].Background=active?Tint:Card;
                    filterButtons[i].BorderBrush=active?Accent:Line;filterButtons[i].Foreground=active?Accent:Fg;
                    AutomationProperties.SetItemStatus(filterButtons[i],active?T("Выбранный фильтр","Selected filter"):String.Empty);
                }
                string prior=selectedService;
                list.Items.Clear();detail.Children.Clear();
                foreach(var entry in entries){
                    if(query.Length>0 && entry.Name.IndexOf(query,StringComparison.OrdinalIgnoreCase)<0 &&
                        (entry.DisplayName??"").IndexOf(query,StringComparison.OrdinalIgnoreCase)<0)continue;
                    if(serviceFilter==1&&!entry.Supported)continue;
                    if(serviceFilter==2&&entry.State!="Running")continue;
                    if(serviceFilter==3&&(entry.Configuration==null||entry.Configuration.Mode!=ServiceStartupMode.Disabled))continue;
                    if(serviceFilter==4&&entry.Backup==null&&entry.RuntimeBackup==null)continue;
                    var row=new StackPanel{Margin=new Thickness(5,3,5,3)};
                    row.Children.Add(Txt(entry.DisplayName+"  ("+entry.Name+")",13,Fg,true));
                    row.Children.Add(Txt(ServiceState(entry.State)+"  ·  "+ServiceMode(entry.Configuration)+(entry.Backup==null&&entry.RuntimeBackup==null?"":"  ·  "+T("Копия","Backup")),12,Muted,false));
                    var item=new ListBoxItem{Content=row,Tag=entry};
                    AutomationProperties.SetName(item,entry.Name+" — "+entry.DisplayName);
                    list.Items.Add(item);
                    if(entry.Name==prior)list.SelectedItem=item;
                }
                count.Text=T("Найдено: ","Results: ")+list.Items.Count+" / "+entries.Length;
                list.Height=Math.Max(72,Math.Min(330,list.Items.Count*42+8));
                if(list.SelectedIndex<0&&list.Items.Count>0)list.SelectedIndex=0;
            };
            search.TextChanged+=delegate{refresh();};
            refresh();
        }

        private void ShowServiceDetail(StackPanel detail,ServiceEntry entry,bool elevated)
        {
            var panel=new StackPanel();
            panel.Children.Add(Txt(entry.DisplayName+"  ("+entry.Name+")",17,Fg,true));
            panel.Children.Add(Txt(ServiceState(entry.State)+"  ·  "+ServiceMode(entry.Configuration),13,Accent,true));
            if(entry.Error!=null)panel.Children.Add(Txt(entry.Error,13,Muted,false));
            var config=entry.Configuration;
            panel.Children.Add(Txt(T("Описание Windows: ","Windows description: ")+
                (String.IsNullOrEmpty(entry.Description)?T("Недоступно","Unavailable"):entry.Description),13,Muted,false));
            string impact=ServiceDisableImpact(entry.Name);
            if(impact!=null)panel.Children.Add(Txt(T("Последствия отключения: ","Effect of disabling: ")+impact,13,Muted,false));
            panel.Children.Add(Txt(T("Рекомендация: ","Recommendation: ")+ServiceRecommendation(entry.Name),13,Fg,true));
            if(config!=null){
                panel.Children.Add(Txt(T("Учетная запись: ","Account: ")+config.Account,13,Muted,false));
                panel.Children.Add(Txt(T("Путь: ","Path: ")+config.BinaryPath,13,Muted,false));
                AddExecutableTrustButton(panel,config.BinaryPath,ExecutableTargetKind.ServiceCommand);
                panel.Children.Add(Txt(T("Зависимости: ","Dependencies: ")+ServiceListText(config.Dependencies),13,Muted,false));
                panel.Children.Add(Txt(T("Зависимые службы: ","Dependent services: ")+ServiceListText(entry.Dependents),13,Muted,false));
            }
            AddServiceDependencyDetails(panel,entry);
            AddServiceTriggerDetails(panel,entry);
            AddServiceFailureDetails(panel,entry);
            AddServiceEventDiagnostics(panel,entry);
            AddServiceRecoveryReview(panel,entry);
            if(entry.Backup!=null){
                var backup=entry.Backup;
                string state=entry.BackupStatus;
                panel.Children.Add(Txt(T("Сохранённый исходный тип запуска: ","Saved original startup mode: ")+ServiceMode(backup.Original),13,Fg,true));
                panel.Children.Add(Txt(ServiceBackupCreationTime(backup.CreatedUtc),13,Muted,false));
                panel.Children.Add(Txt(state=="Conflict"?T("Конфликт: настройки отличаются от резервной копии. Откат заблокирован.","Conflict: configuration differs from the backup. Rollback is blocked."):
                    state=="Original"?T("Исходная конфигурация уже присутствует. Можно завершить восстановление.","Original configuration is already present. Recovery can be finalized."):
                    state=="Unverified"?(backup.RestorePending?
                        T("Предыдущий запрос восстановления не был подтверждён. Восстановите исходный тип в оснастке Windows и обновите список.",
                            "A previous recovery request was not confirmed. Restore the original mode in Windows Services and refresh the list."):
                        T("Целевой тип запуска не подтверждён журналом. Восстановите исходный тип в оснастке Windows и обновите список.",
                            "The target startup mode was not recorded as verified. Restore the original mode in Windows Services and refresh the list.")):
                    T("Изменение соответствует сохранённой копии. Доступен откат.","Change matches the saved backup. Rollback is available."),13,Muted,false));
                if(entry.Supported&&elevated&&(state=="Original"||state=="Changed")&&entry.RuntimeBackup==null){
                    var rollback=Btn(T("Восстановить исходный тип запуска","Restore original startup mode"),delegate{
                        string title=T("Восстановить тип запуска?","Restore startup mode?");
                        var intent=state=="Original"?ServiceRestoreIntent.FinalizeOriginal:ServiceRestoreIntent.ReverseVerifiedTarget;
                        string summary=state=="Original"?entry.Name+"\n"+ServiceMode(backup.Original)+"\n\n"+
                            T("Winquora проверит исходную конфигурацию и завершит восстановление.","Winquora will verify the original configuration and finalize recovery."):
                            entry.Name+"\n"+ServiceMode(config)+" → "+ServiceMode(backup.Original)+"\n\n"+
                            T("Winquora проверит конфигурацию службы и резервную копию. Если служба изменилась, откат будет остановлен.","Winquora verifies the service configuration and backup. A conflicting change stops recovery.");
                        if(PreviewConfirm(title,summary,T("Восстановить","Restore"))){bool english=en;RunAction(title,()=>ServiceManager.Restore(backup,config,intent,english));}
                    },true);rollback.HorizontalAlignment=HorizontalAlignment.Left;panel.Children.Add(rollback);
                }
            }else if(entry.Supported&&elevated&&entry.RuntimeBackup==null){
                var actions=new WrapPanel();
                foreach(var mode in new[]{ServiceStartupMode.Automatic,ServiceStartupMode.Manual,ServiceStartupMode.Disabled}){
                    var target=mode;
                    if(target==config.Mode || ((target==ServiceStartupMode.Disabled||config.Mode==ServiceStartupMode.Disabled)&&
                        (entry.Dependents==null||entry.Dependents.Length!=0||!String.IsNullOrEmpty(config.LoadGroup))))continue;
                    string label=ServiceMode(config.WithMode(target));
                    actions.Children.Add(Btn(label,delegate{
                        string title=T("Изменить тип запуска?","Change startup mode?");
                        string summary=entry.DisplayName+"  ("+entry.Name+")\n"+ServiceMode(config)+" → "+label+"\n"+
                            T("Состояние: ","State: ")+ServiceState(entry.State)+"\n"+
                            T("Зависимости: ","Dependencies: ")+ServiceListText(config.Dependencies)+"\n"+
                            T("Зависимые службы: ","Dependent services: ")+ServiceListText(entry.Dependents)+"\n\n"+
                            (target==ServiceStartupMode.Disabled&&impact!=null?impact+"\n\n":"")+
                            T("Перед изменением будет сохранён исходный тип запуска. Изменение может повлиять на доступность соответствующей функции Windows. Текущий процесс службы не запускается и не останавливается.",
                              "The original startup configuration is saved before the change. The related Windows feature may be affected. The current service process is not started or stopped.");
                        if(PreviewConfirm(title,summary,T("Применить","Apply"))){bool english=en;RunAction(title,()=>ServiceManager.Apply(config,target,english));}
                    },false));
                }
                panel.Children.Add(actions);
                if(entry.Dependents!=null&&(entry.Dependents.Length!=0||!String.IsNullOrEmpty(config.LoadGroup)))
                    panel.Children.Add(Txt(T("Обратимое отключение заблокировано из-за зависимых служб или участия в группе загрузки.","Reversible disabling is blocked by dependent services or load-order group membership."),13,Muted,false));
            }else if(!entry.Supported)panel.Children.Add(Txt(T("Инвентаризация: изменение этой службы в Winquora недоступно.","Inventory only. Changes to this service are unavailable in Winquora."),13,Muted,false));
            if(entry.RuntimeBackup!=null)panel.Children.Add(Txt(T("Изменение типа запуска недоступно, пока не завершено восстановление состояния службы.","Startup-mode changes are blocked until runtime recovery is finalized."),13,Muted,false));
            ShowServiceRuntimeControls(panel,entry,elevated,impact);
            detail.Children.Add(Surface(panel));
        }

        private bool ServiceRuntimeReady(ServiceEntry entry)
        {
            var configuration=entry.Configuration;
            var observation=entry.RuntimeObservation;
            return entry.Supported&&ServiceRuntimeManager.OwnProcess(configuration)&&configuration.Mode!=ServiceStartupMode.Disabled&&
                String.IsNullOrEmpty(configuration.LoadGroup)&&entry.Dependents!=null&&entry.Dependents.Length==0&&
                entry.RuntimeUnavailable==null&&observation!=null&&
                (observation.State==ServiceRuntimeState.Stopped||
                    (observation.State==ServiceRuntimeState.Running&&observation.CanStop&&observation.HasRunningIdentity));
        }

        private string ServiceRuntimePreview(ServiceEntry entry,ServiceRuntimeState target,string impact)
        {
            return entry.DisplayName+"  ("+entry.Name+")\n"+
                ServiceState(entry.RuntimeObservation==null?entry.State:entry.RuntimeObservation.State.ToString())+" → "+ServiceState(target.ToString())+"\n"+
                T("Тип запуска: ","Startup mode: ")+ServiceMode(entry.Configuration)+"\n"+
                T("Зависимости: ","Dependencies: ")+ServiceListText(entry.Configuration.Dependencies)+"\n"+
                T("Зависимые службы: ","Dependent services: ")+ServiceListText(entry.Dependents)+"\n\n"+
                (target==ServiceRuntimeState.Stopped&&impact!=null?impact+"\n\n":"")+
                T("Winquora проверит конфигурацию и состояние службы. Для запуска и остановки требуются уже работающие зависимости и отсутствие зависимых служб. Службы могут самостоятельно изменить состояние, а приложения — потерять незавершённые операции. Восстановление возвращает состояние запуска службы, но не её прежний процесс или данные приложения.",
                  "Winquora checks the service configuration and state. Start and stop require dependencies to be already running and no dependent services. Services may change state on their own, and apps may lose unfinished operations. Recovery restores the running or stopped state, not the former process or application data.");
        }

        private void ShowServiceRuntimeControls(StackPanel panel,ServiceEntry entry,bool elevated,string impact)
        {
            if(entry.RuntimeBackup==null&&!entry.Supported)return;
            panel.Children.Add(Txt(T("Состояние службы","Runtime state"),15,Fg,true));
            if(entry.Backup!=null){
                panel.Children.Add(Txt(T("Запуск и остановка недоступны, пока сохранена резервная копия типа запуска.","Start and stop are blocked while a startup-mode backup is pending."),13,Muted,false));
                return;
            }
            if(entry.RuntimeBackup!=null){
                var backup=entry.RuntimeBackup;
                string state=entry.RuntimeBackupStatus;
                panel.Children.Add(Txt(T("Исходное состояние: ","Saved original state: ")+ServiceState(backup.Original.State.ToString()),13,Fg,true));
                panel.Children.Add(Txt(ServiceBackupCreationTime(backup.CreatedUtc),13,Muted,false));
                string message=state=="Original"?T("Исходное состояние уже присутствует. Восстановление можно завершить.","Original state is already present. Recovery can be finalized."):
                    state=="Pending"?T("Служба переходит в другое состояние. Обновите список после завершения перехода.","Service state is changing. Refresh the list after the transition."):
                    state=="Unverified"?(backup.RestorePending?
                        T("Предыдущий запрос восстановления не был подтверждён. Восстановите исходное состояние в оснастке Windows и обновите список.",
                            "A previous recovery request was not confirmed. Restore the original state in Windows Services and refresh the list."):
                        T("Целевое состояние не было зафиксировано в резервной копии. Восстановите исходное состояние в оснастке Windows и обновите список.",
                            "The target observation was not recorded in the backup. Restore the original state in Windows Services and refresh the list.")):
                    state=="Unavailable"?T("Общий процесс службы не позволяет подтвердить её экземпляр. Восстановите исходное состояние вручную в оснастке Windows, затем обновите список.","The shared service host cannot identify the individual service instance. Restore the original state manually in Windows Services, then refresh the list."):
                    state=="Changed"?T("Состояние соответствует ожидаемому изменению. Можно проверить возможность восстановления.","The state matches the expected change. Recovery conditions can be checked."):
                    T("Конфликт конфигурации, процесса или состояния. Резервная копия сохранена.","Configuration, process or state conflict. Recovery backup retained.");
                panel.Children.Add(Txt(message,13,Muted,false));
                if(entry.Supported&&elevated&&(state=="Original"||(state=="Changed"&&ServiceRuntimeReady(entry)))){
                    var rollback=Btn(T("Восстановить исходное состояние службы","Restore original runtime state"),delegate{
                        string title=T("Восстановить состояние службы?","Restore runtime state?");
                        string summary=state=="Original"?entry.DisplayName+"  ("+entry.Name+")\n"+
                            ServiceState(backup.Original.State.ToString())+"\n\n"+
                            T("Winquora проверит исходную конфигурацию и состояние, затем завершит восстановление.","Winquora will verify the original configuration and state, then finalize recovery."):
                            ServiceRuntimePreview(entry,backup.Original.State,impact);
                        var intent=state=="Original"?ServiceRestoreIntent.FinalizeOriginal:ServiceRestoreIntent.ReverseVerifiedTarget;
                        if(PreviewConfirm(title,summary,T("Восстановить","Restore"))){bool english=en;
                            RunServiceRuntimeAction(title,intent==ServiceRestoreIntent.ReverseVerifiedTarget,
                                cancellation=>ServiceRuntimeManager.Restore(backup,entry.Configuration,entry.RuntimeObservation,intent,english,cancellation));}
                    },true);
                    rollback.HorizontalAlignment=HorizontalAlignment.Left;panel.Children.Add(rollback);
                }else if(state=="Changed"&&!String.IsNullOrEmpty(entry.RuntimeUnavailable))
                    panel.Children.Add(Txt(entry.RuntimeUnavailable,13,Muted,false));
                return;
            }
            if(ServiceRuntimeReady(entry)){
                if(!elevated)return;
                var target=ServiceRuntimeManager.Opposite(entry.RuntimeObservation.State);
                string action=target==ServiceRuntimeState.Running?T("Запустить службу","Start service"):T("Остановить службу","Stop service");
                var button=Btn(action,delegate{
                    string title=target==ServiceRuntimeState.Running?T("Запустить службу?","Start service?"):T("Остановить службу?","Stop service?");
                    string summary=ServiceRuntimePreview(entry,target,impact)+"\n\n"+
                        T("Перед запросом управления службой будет сохранено её исходное состояние.","The original runtime state will be saved before sending the service control request.");
                    if(PreviewConfirm(title,summary,action)){bool english=en;RunServiceRuntimeAction(title,true,
                        cancellation=>ServiceRuntimeManager.Apply(entry.Configuration,entry.RuntimeObservation,target,english,cancellation));}
                },false);button.HorizontalAlignment=HorizontalAlignment.Left;panel.Children.Add(button);
            }else if(!ServiceRuntimeManager.OwnProcess(entry.Configuration))
                panel.Children.Add(Txt(T("Управление состоянием доступно только для служб с собственным процессом.","Runtime controls require a service with its own process."),13,Muted,false));
            else if(!String.IsNullOrEmpty(entry.RuntimeUnavailable))
                panel.Children.Add(Txt(T("Запуск и остановка недоступны: ","Start and stop unavailable: ")+entry.RuntimeUnavailable,13,Muted,false));
        }

        private void RunServiceRuntimeAction(string title,bool mayControl,Func<CancellationToken,string> operation)
        {
            if(serviceRuntimeCancellation!=null||closed)return;
            var cancellation=new CancellationTokenSource();
            serviceRuntimeCancellation=cancellation;
            var dialog=new Window{Owner=this,Title=title,Width=Math.Min(570,Width-50),Height=255,MinWidth=350,MinHeight=220,
                Background=Bg,Foreground=Fg,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=FontFamily};
            var panel=new StackPanel{Margin=new Thickness(18)};
            dialog.Content=panel;
            panel.Children.Add(Txt(mayControl?T("Проверка запроса управления службой","Verifying service control request"):
                T("Проверка исходного состояния и журнала","Checking original state and recovery journal"),17,Fg,true));
            var status=Txt(mayControl?
                T("Winquora проверяет службу и журнал. Windows может продолжать уже отправленный запрос, если прекратить ожидание.",
                  "Winquora is checking the service and journal. Windows may continue a submitted request if you stop waiting."):
                T("Winquora проверяет исходное состояние перед завершением восстановления.",
                  "Winquora is verifying the original state before finalizing recovery."),14,Muted,false);
            status.Margin=new Thickness(0,8,0,10);panel.Children.Add(status);
            if(BrandDesign.Motion)panel.Children.Add(new ProgressBar{Height=5,IsIndeterminate=true,Foreground=Accent});
            Button cancel=null;
            Action requestCancellation=delegate{
                cancellation.Cancel();
                status.Text=T("Прекращение ожидания запрошено. Дождитесь завершения текущего запроса Windows.",
                    "Stop waiting requested. Waiting for the current Windows call to return.");
                if(cancel!=null)cancel.IsEnabled=false;
            };
            cancel=Btn(T("Прекратить ожидание","Stop waiting"),requestCancellation,false);
            cancel.HorizontalAlignment=HorizontalAlignment.Left;cancel.Margin=new Thickness(0,10,0,0);panel.Children.Add(cancel);
            bool finished=false;
            string result=null;
            dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs args){
                if(!finished){args.Cancel=true;requestCancellation();}
            };
            dialog.Loaded+=async delegate{
                try{result=await Task.Run(()=>operation(cancellation.Token));}
                catch(OperationCanceledException){
                    result=mayControl?
                        T("Ожидание прекращено. Windows может продолжить уже отправленный запрос. Обновите список служб и проверьте сохранённую запись восстановления перед новым действием.",
                          "Waiting stopped. Windows may continue a submitted request. Refresh the service list and review any saved recovery entry before another action."):
                        T("Завершение восстановления отменено. Обновите список и проверьте исходное состояние и журнал.",
                          "Recovery finalization was canceled. Refresh the list and review the original state and journal.");
                }catch(Exception error){result=error.GetBaseException().Message;}
                finally{finished=true;dialog.Close();}
            };
            UpdateStatus();
            try{dialog.ShowDialog();}
            finally{
                serviceRuntimeCancellation=null;cancellation.Dispose();
                if(!closed)UpdateStatus();
            }
            if(!closed&&result!=null){cache.Clear();ResetHomeAssessment();Render();ReportDialog(title,result);}
        }
    }
}
