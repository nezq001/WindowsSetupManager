using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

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
            body.Children.Add(Txt(T("Удаление доступно только для проверенных приложений. Решение принимает Windows. Данные могут быть потеряны. Отмены нет.",
                "Only verified apps can be removed, subject to Windows policy. Local data may be lost. No undo is available."),13,Muted,false));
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
                var installed=apps.Where(a=>a.State!="Absent").OrderByDescending(a=>a.State=="Removable").ThenBy(a=>a.Label).ToArray();
                results.Children.Add(Txt(String.Format(T("Установлено из списка: {0}  ·  Можно удалить: {1}","Installed from catalog: {0}  ·  Eligible for removal: {1}"),
                    installed.Length,installed.Count(a=>a.State=="Removable")),14,Fg,true));
                foreach(var app in installed)results.Children.Add(OptionalAppRow(app,english));
                if(apps.Length==installed.Length)return;
                var absent=new StackPanel();
                absent.Children.Add(Txt(T("Наличие приложения зависит от Microsoft Store. Повторная установка не восстанавливает локальные данные.",
                    "Availability depends on Microsoft Store. Reinstalling does not restore local data."),13,Muted,false));
                foreach(var app in apps.Where(a=>a.State=="Absent").OrderBy(a=>a.Label))absent.Children.Add(OptionalAppRow(app,english));
                results.Children.Add(new Expander{Header=T("Не установлено","Not installed")+" ("+(apps.Length-installed.Length)+")",
                    Foreground=Fg,Content=absent,IsExpanded=installed.Length==0,Margin=new Thickness(0,10,0,0)});
            }catch(Exception error){
                if(token!=revision||closed)return;
                results.Children.Clear();results.Children.Add(Surface(Txt(T("Инвентаризация недоступна. ","Inventory unavailable. ")+error.GetBaseException().Message,13,Muted,false)));
            }
        }

        private UIElement OptionalAppRow(OptionalAppInfo entry,bool english){
            var row=new DockPanel{LastChildFill=true};
            var info=new StackPanel();
            info.Children.Add(Txt(entry.Label+(String.IsNullOrEmpty(entry.Version)?"":"  ·  "+entry.Version),14,Fg,true));
            string purpose=SystemEngine.OptionalAppPurpose(entry.Name,english);
            info.Children.Add(Txt(purpose,13,Muted,false));
            Button action=null;
            if(entry.State=="Removable"){
                action=Btn(T("Удалить…","Remove…"),delegate{
                    string title=T("Удалить ","Remove ")+entry.Label+"?";
                    string reinstall=SystemEngine.OptionalAppStoreUri(entry.Name)==null?
                        T("Проверенной ссылки для повторной установки нет.","No verified reinstall link is available."):
                        T("После удаления ссылка на Microsoft Store появится в списке «Не установлено».","After removal, find the Microsoft Store link under Not installed.");
                    string details=purpose+"\n"+reinstall+"\n\n"+entry.FullName+"\n\n"+T("Только для текущего пользователя. Сохраните файлы и закройте приложение. Локальные данные могут быть потеряны безвозвратно. Отмены нет. Повторная установка не гарантируется.",
                        "Current user only. Save your files and close the app. Local data may be permanently lost. There is no undo. Reinstallation is not guaranteed.");
                    if(PreviewConfirm(title,details,T("Удалить ","Remove ")+entry.Label))
                        RunAction(entry.Label,()=>SystemEngine.RemoveOptionalApp(entry,english));
                },false);
            }else if(entry.State=="Absent"){
                string uri=SystemEngine.OptionalAppStoreUri(entry.Name);
                if(uri==null)info.Children.Add(Txt(T("Нет проверенной ссылки на Microsoft Store.","No verified Microsoft Store link."),12,Muted,false));
                else action=Btn(T("Открыть в Microsoft Store","View in Microsoft Store"),delegate{
                    try{Process.Start(new ProcessStartInfo(uri){UseShellExecute=true});}
                    catch(Exception error){MessageBox.Show(this,T("Не удалось открыть Microsoft Store. ","Could not open Microsoft Store. ")+error.GetBaseException().Message,entry.Label);}
                },false);
            }else info.Children.Add(Txt(T("Удаление недоступно. ","Removal unavailable. ")+SystemEngine.OptionalAppReason(entry,english),12,Muted,false));
            if(action!=null){
                AutomationProperties.SetName(action,action.Content+" — "+entry.Label);
                action.Margin=new Thickness(8,0,0,0);
                DockPanel.SetDock(action,Dock.Right);
                row.Children.Add(action);
            }
            row.Children.Add(info);
            return new Border{Child=row,Padding=Pad(0,7),BorderBrush=Line,BorderThickness=new Thickness(0,0,0,1),ToolTip=entry.Family};
        }
    }
}
