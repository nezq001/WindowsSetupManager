using System;
using System.Diagnostics;
using System.Linq;
using System.Windows.Automation;
using System.Windows;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private bool reviewingStartup;
        private void ReviewSignIn(){
            if(startupTaskRead!=null||startupFolderRead!=null||startupFolderChanging)return;
            reviewingStartup=true;
            startupTaskQuery="";
            StartStartupFolderRead();
            StartStartupTaskRead();
        }
        private void RenderStartupPanel(){
            Heading(T("Автозагрузка","Startup"),T("Управление регистрациями запуска программ при входе текущего пользователя.","Manage program registrations for the current user's sign-in."));
            var intro=new StackPanel();
            var start=Btn(T("Ускорить загрузку Windows","Review startup performance"),ReviewSignIn,true);
            start.HorizontalAlignment=HorizontalAlignment.Left;
            start.IsEnabled=startupFolderRead==null && startupTaskRead==null && !startupFolderChanging;
            intro.Children.Add(start);
            intro.Children.Add(Txt(T("Проверим папку автозагрузки, задачи и записи Run. Выберите, что не нужно при входе. Без подтверждения ничего не отключается.",
                "Review the Startup folder, scheduled tasks and Run entries. Choose what you do not need at sign-in. Nothing is disabled without confirmation."),13,Muted,false));
            var links=new WrapPanel{Margin=new Thickness(0,8,0,0)};
            if(reviewingStartup)intro.Children.Add(links);
            body.Children.Add(Surface(intro));
            var tools=new WrapPanel();body.Children.Add(tools);
            tools.Children.Add(Btn(T("Обновить список","Refresh list"),Render,true));
            tools.Children.Add(Btn(T("Параметры автозагрузки Windows","Windows startup settings"),()=>
                Process.Start(new ProcessStartInfo("ms-settings:startupapps"){UseShellExecute=true}),false));
            tools.Children.Add(Btn(T("Другие источники автозагрузки","Other startup sources"),delegate{
                bool english=en;RunRead("startup-sources",T("Полная инвентаризация автозагрузки","Startup inventory"),()=>SystemEngine.Read("startup",english));
            },false));
            RenderStartupFolderPanel();
            var folder=(FrameworkElement)body.Children[body.Children.Count-1];
            RenderStartupTaskPanel();
            var tasks=(FrameworkElement)body.Children[body.Children.Count-1];
            var info=new StackPanel();
            info.Children.Add(Txt(T("Записи текущего пользователя (Run)","Current user registrations (Run)"),17,Fg,true));
            info.Children.Add(Txt(T("Выберите конкретную запись. Winluma сохранит её команду и тип перед отключением. Действие влияет на следующий вход в Windows. Оценка влияния на скорость загрузки и состояние переключателя Windows здесь недоступны.",
                "Select an individual registration. Winluma saves its command and type before disabling it. The change affects the next Windows sign-in. Startup impact and Windows' startup toggle state are unavailable here."),13,Muted,false));
            body.Children.Add(Surface(info));
            int? registrations=null;
            try{
                var entries=StartupManager.List();
                registrations=entries.Count(x=>x.State=="Registered");
                if(entries.Length==0)body.Children.Add(Surface(Txt(T("Записей Run нет.","No Run registrations."),14,Muted,false)));
                foreach(var e in entries){
                    var entry=e;var panel=new StackPanel();
                    panel.Children.Add(Txt(String.IsNullOrEmpty(entry.Name)?T("Значение по умолчанию","Default value"):entry.Name,16,Fg,true));
                    string status=entry.State=="Registered"?T("Зарегистрировано","Registered"):
                        entry.State=="Disabled"?T("Отключено в Winluma","Disabled in Winluma"):
                        entry.State=="AlreadyRegistered"?T("Исходная регистрация существует","Original registration present"):
                        entry.State=="Conflict"?T("Конфликт с изменённой записью","Conflicting registration"):
                        T("Недоступный для изменения тип","Unsupported registry type");
                    panel.Children.Add(Txt(status+"  ·  "+entry.Kind,13,Accent,true));
                    if(entry.Command!=null){var line=Txt(entry.Command,12,Muted,false);line.Margin=new Thickness(0,6,0,6);panel.Children.Add(line);}
                    AddExecutableTrustButton(panel,entry.Command,ExecutableTargetKind.CurrentUserCommand);
                    if(entry.State=="Registered"||entry.State=="Disabled"||entry.State=="AlreadyRegistered"){
                        bool restore=entry.BackupId.HasValue;
                        string title=restore?T("Восстановить запись?","Restore startup entry?"):T("Отключить запись?","Disable startup entry?");
                        string action=restore?T("Восстановить","Restore"):T("Отключить","Disable");
                        var button=Btn(action,delegate{
                            string detail=entry.Name+"\n"+entry.Command+"\n\n"+(restore?
                                T("Команда и тип будут восстановлены из журнала. Если запись изменена другой программой, операция остановится.","The exact command and registry type will be restored from the journal. A conflicting registration stops recovery."):
                                T("Будет сохранена резервная копия и удалена регистрация Run. Возможны изменения фонового поведения программы после следующего входа. Запись можно вернуть.","A backup is saved before removing the Run registration. This may affect the application's background behavior at the next sign-in. The entry can be restored."));
                            if(!PreviewConfirm(title,detail,action))return;bool english=en;
                            RunAction(title,()=>restore?StartupManager.Restore(entry,english):StartupManager.Disable(entry,english));
                        },false);
                        AutomationProperties.SetName(button,action+" — "+entry.Name);
                        button.HorizontalAlignment=HorizontalAlignment.Left;panel.Children.Add(button);
                    }
                    body.Children.Add(Surface(panel));
                }
            }catch(Exception error){body.Children.Add(Surface(Txt(error.GetBaseException().Message,13,Muted,false)));}
            if(reviewingStartup){
                string pending=T("Проверяем…","Reading…"),partial=T("Неполный список","Partial list");
                string folderCount=startupFolderRead!=null?pending:startupFolderSnapshot==null||!startupFolderSnapshot.IsAvailable?
                    CountText(null):startupFolderSnapshot.IsLimited?partial:startupFolderSnapshot.Entries.Count(x=>x.CanDisable).ToString();
                string taskCount=startupTaskRead!=null?pending:startupTaskSnapshot==null?CountText(null):
                    startupTaskSnapshot.Status!=ScheduledStartupStatus.Complete||startupTaskSnapshot.Entries==null?partial:startupTaskSnapshot.Entries.Length.ToString();
                links.Children.Add(Btn(T("Ярлыки для отключения · ","Eligible shortcuts · ")+folderCount,()=>folder.BringIntoView(new Rect(0,0,1,1)),false));
                links.Children.Add(Btn(T("Задачи для просмотра · ","Tasks to inspect · ")+taskCount,()=>tasks.BringIntoView(new Rect(0,0,1,1)),false));
                links.Children.Add(Btn("Run · "+CountText(registrations),()=>info.BringIntoView(),false));
                intro.Children.Add(Txt(T("Начните со знакомых приложений. Не отключайте средства защиты. Наличие записи не доказывает замедление.",
                    "Start with apps you recognize. Leave security tools enabled. An entry alone does not prove a slowdown."),13,Muted,false));
            }
            AddReadStatus();
        }
    }
}
