using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Wsm
{
    public partial class Shell
    {
        private void RenderAppManagementPanel(){
            Heading(T("Приложения Windows","Windows apps"),T("Дополнительные приложения Microsoft для текущего пользователя.","Optional Microsoft apps for the current user."));
            var tools=new WrapPanel();body.Children.Add(tools);
            tools.Children.Add(Btn(T("Обновить список","Refresh list"),Render,true));
            tools.Children.Add(Btn(T("Все установленные приложения","All installed apps"),delegate{
                bool english=en;RunRead("app-inventory",T("Инвентаризация приложений","App inventory"),()=>SystemEngine.Read("apps",english));
            },false));
            tools.Children.Add(Btn(T("Параметры приложений Windows","Windows app settings"),()=>
                Process.Start(new ProcessStartInfo("ms-settings:appsfeatures"){UseShellExecute=true}),false));
            body.Children.Add(Surface(Txt(T("Удаление выполняется только для текущего пользователя. Оно может привести к потере локальных данных. Автоматического отката нет. Microsoft Store может предложить повторную установку, но наличие приложения и восстановление данных не гарантируются.","Removal applies to the current user and may permanently delete local app data. Automatic undo is unavailable. Microsoft Store may offer reinstallation, subject to app availability; data recovery is not guaranteed."),13,Muted,false)));
            var results=new StackPanel();body.Children.Add(results);
            results.Children.Add(Txt(T("Чтение пакетов Windows…","Reading Windows packages…"),14,Muted,false));
            LoadOptionalApps(revision,results,en);
            AddReadStatus();
        }

        private async void LoadOptionalApps(int token,StackPanel results,bool english){
            try{
                var apps=await Task.Run(()=>SystemEngine.OptionalAppInventory());
                if(token!=revision||closed)return;
                results.Children.Clear();
                results.Children.Add(Txt(String.Format(T("Зарегистрировано: {0}  •  Доступно к удалению: {1}","Registered: {0}  •  Eligible for removal: {1}"),apps.Count(a=>a.State!="Absent"),apps.Count(a=>a.State=="Removable")),14,Fg,true));
                foreach(var app in apps.OrderBy(a=>a.State=="Absent").ThenBy(a=>a.Label)){
                    var entry=app;var panel=new StackPanel();
                    panel.Children.Add(Txt(entry.Label,16,Fg,true));
                    string status=entry.State=="Absent"?T("Не установлено","Not installed"):entry.State=="Removable"?T("Доступно к удалению","Eligible for removal"):T("Удаление недоступно","Removal unavailable");
                    panel.Children.Add(Txt(status+(String.IsNullOrEmpty(entry.Version)?"":"  ·  "+entry.Version),13,Accent,true));
                    panel.Children.Add(Txt(entry.Family,12,Muted,false));
                    panel.Children.Add(Txt(SystemEngine.OptionalAppReason(entry,english),13,Muted,false));
                    var actions=new WrapPanel();panel.Children.Add(actions);
                    if(entry.State=="Removable")actions.Children.Add(Btn(T("Удалить","Remove"),delegate{
                        string title=T("Удалить приложение?","Remove app?");
                        string details=entry.Label+"\n"+entry.FullName+"\n\n"+T("Приложение будет удалено только для текущего пользователя. Локальные данные могут быть потеряны безвозвратно. Автоматического отката нет. Возможность повторной установки зависит от Microsoft Store.","The app will be removed for the current user. Local app data may be permanently lost. Automatic undo is unavailable. Reinstallation depends on Microsoft Store availability.");
                        if(PreviewConfirm(title,details,T("Удалить приложение","Remove app")))RunAction(entry.Label,()=>SystemEngine.RemoveOptionalApp(entry,english));
                    },false));
                    actions.Children.Add(Btn(T("Поиск в Microsoft Store","Search Microsoft Store"),delegate{
                        try{Process.Start(new ProcessStartInfo(SystemEngine.OptionalAppStoreUri(entry.Name)){UseShellExecute=true});}
                        catch(Exception error){MessageBox.Show(this,error.GetBaseException().Message,Title);}
                    },false));
                    results.Children.Add(Surface(panel));
                }
            }catch(Exception error){
                if(token!=revision||closed)return;
                results.Children.Clear();results.Children.Add(Surface(Txt(T("Инвентаризация недоступна. ","Inventory unavailable. ")+error.GetBaseException().Message,13,Muted,false)));
            }
        }
    }
}
