using System;
using System.Diagnostics;
using System.Linq;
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
        private Task<ServiceEntry[]> serviceRead;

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
            Heading(T("Службы Windows","Windows services"),T("Инвентаризация служб и безопасное изменение типа запуска отдельных дополнительных служб.","Inventory services and manage startup modes for selected optional services."));
            var tools=new WrapPanel();
            body.Children.Add(tools);
            tools.Children.Add(Btn(T("Обновить список","Refresh list"),Render,true));
            tools.Children.Add(Btn(T("Открыть службы Windows","Open Windows Services"),delegate{
                try{Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory,"services.msc")){UseShellExecute=true});}
                catch(Exception error){MessageBox.Show(this,error.GetBaseException().Message,Title);}
            },false));
            bool elevated=ServiceManager.Administrator;
            body.Children.Add(Surface(Txt(
                elevated?T("Доступ администратора. Изменения сохраняют исходный тип запуска и вступают в силу при последующих запусках службы. Остановка и запуск работающих служб выполняются в оснастке Windows.",
                           "Administrator access. Changes preserve the previous startup mode and affect subsequent service starts. Use the Windows Services console to start or stop running services."):
                         T("Доступ только для чтения. Для изменений запустите установленную копию Winquora от имени администратора. Запуск и остановка служб доступны в оснастке Windows.",
                           "Read-only access. To make changes, launch the installed Winquora as administrator. Start and stop services in the Windows Services console."),
                13,Muted,false)));
            var loading=Txt(T("Чтение служб Windows…","Reading Windows services…"),14,Muted,false);
            body.Children.Add(loading);
            int token=revision;
            if(serviceRead==null || serviceRead.IsCompleted)
                serviceRead=Task.Run(()=>ServiceManager.List());
            var pendingRead=serviceRead;
            try{
                var entries=await pendingRead;
                if(token!=revision||closed)return;
                body.Children.Remove(loading);
                ShowServiceInventory(entries,elevated);
            }catch(Exception error){
                if(token==revision&&!closed)loading.Text=error.GetBaseException().Message;
            }finally{
                if(serviceRead==pendingRead)serviceRead=null;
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
                    if(serviceFilter==4&&entry.Backup==null)continue;
                    var row=new StackPanel{Margin=new Thickness(5,3,5,3)};
                    row.Children.Add(Txt(entry.DisplayName+"  ("+entry.Name+")",13,Fg,true));
                    row.Children.Add(Txt(ServiceState(entry.State)+"  ·  "+ServiceMode(entry.Configuration)+(entry.Backup==null?"":"  ·  "+T("Копия","Backup")),12,Muted,false));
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
                panel.Children.Add(Txt(T("Зависимости: ","Dependencies: ")+ServiceListText(config.Dependencies),13,Muted,false));
                panel.Children.Add(Txt(T("Зависимые службы: ","Dependent services: ")+ServiceListText(entry.Dependents),13,Muted,false));
            }
            if(entry.Backup!=null){
                var backup=entry.Backup;
                string state=entry.BackupStatus;
                panel.Children.Add(Txt(T("Сохранённый исходный тип запуска: ","Saved original startup mode: ")+ServiceMode(backup.Original),13,Fg,true));
                panel.Children.Add(Txt(state=="Conflict"?T("Конфликт: настройки отличаются от резервной копии. Откат заблокирован.","Conflict: configuration differs from the backup. Rollback is blocked."):
                    state=="Original"?T("Исходная конфигурация уже присутствует. Можно завершить восстановление.","Original configuration is already present. Recovery can be finalized."):
                    T("Изменение соответствует сохранённой копии. Доступен откат.","Change matches the saved backup. Rollback is available."),13,Muted,false));
                if(entry.Supported&&elevated&&state!="Conflict"){
                    var rollback=Btn(T("Восстановить исходный тип запуска","Restore original startup mode"),delegate{
                        string title=T("Восстановить тип запуска?","Restore startup mode?");
                        string summary=entry.Name+"\n"+ServiceMode(config)+" → "+ServiceMode(backup.Original)+"\n\n"+
                            T("Winquora проверит конфигурацию службы и резервную копию. Если служба изменилась, откат будет остановлен.","Winquora verifies the service configuration and backup. A conflicting change stops recovery.");
                        if(PreviewConfirm(title,summary,T("Восстановить","Restore"))){bool english=en;RunAction(title,()=>ServiceManager.Restore(backup,english));}
                    },true);rollback.HorizontalAlignment=HorizontalAlignment.Left;panel.Children.Add(rollback);
                }
            }else if(entry.Supported&&elevated){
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
            detail.Children.Add(Surface(panel));
        }
    }
}
