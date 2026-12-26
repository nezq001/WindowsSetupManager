using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Wsm {
public partial class Shell {
    private static string PackageMark(string id) {
        switch(id){
            case "Mozilla.Firefox":return "\uE774";
            case "Valve.Steam":return "\uE7FC";
            case "7zip.7zip":return "\uE8B7";
            case "VideoLAN.VLC":return "\uE714";
            case "TheDocumentFoundation.LibreOffice":return "\uE8A5";
            case "Microsoft.PowerToys":return "\uE90F";
            case "WiresharkFoundation.Wireshark":return "\uE839";
            case "KeePassXCTeam.KeePassXC":return "\uE72E";
            default:return "\uE943";
        }
    }
    private void Software(){
        Heading(T("Установка программ","Software center"),T("Выберите программы из каталога WinGet. Перед запуском можно проверить весь список.",
            "Choose apps from the WinGet catalog. Review the full list before starting."));
        var controls=new StackPanel();
        var filters=new DockPanel();
        var only=new CheckBox{Content=T("Только выбранные","Selected only"),Foreground=Fg,
            VerticalAlignment=VerticalAlignment.Center,Margin=Pad(12,0),Tag="only-selected"};
        DockPanel.SetDock(only,Dock.Right);filters.Children.Add(only);
        var find=new TextBox{Tag="package-search",Background=Bg,Foreground=Fg,CaretBrush=Fg,BorderBrush=Line,
            FontSize=14,Padding=Pad(10,7),MaxLength=100,VerticalContentAlignment=VerticalAlignment.Center};
        var hint=Txt(T("Поиск по названию, категории или ID","Search by name, category or ID"),14,Muted,false);
        hint.IsHitTestVisible=false;hint.Margin=Pad(12,0);
        AutomationProperties.SetName(find,hint.Text);
        var box=new Grid();box.Children.Add(find);box.Children.Add(hint);filters.Children.Add(box);
        controls.Children.Add(filters);
        var actions=new WrapPanel{Margin=new Thickness(0,13,0,0)};
        var selection=Txt("",15,Accent,true);selection.Margin=new Thickness(0,0,16,7);
        actions.Children.Add(selection);
        var requiresSelection=new List<Button>();
        foreach(string op in new[]{"install","upgrade","uninstall"}){
            var label=op=="install"?T("Установить","Install"):op=="upgrade"?T("Обновить","Upgrade"):T("Удалить","Uninstall");
            var button=Btn(label,()=>PreviewPackages(op,label),op=="install");
            requiresSelection.Add(button);actions.Children.Add(button);
        }
        var clear=Btn(T("Снять все отметки","Clear selection"),delegate{packages.Clear();Render();},false);
        requiresSelection.Add(clear);actions.Children.Add(clear);
        controls.Children.Add(actions);
        var summary=Txt("",13,Muted,false);
        controls.Children.Add(summary);body.Children.Add(Surface(controls));
        var tools=new WrapPanel();
        tools.Children.Add(Btn(T("Проверить WinGet","Check WinGet"),delegate{
            bool english=en;
            RunRead("winget-source","WinGet",()=>SystemEngine.CheckWinGet(english));
        },false));
        tools.Children.Add(Btn(T("Импорт","Import"),delegate{
            string file=Browse(false,"wsm-apps");if(file==null)return;
            var ids=SoftwareEngine.Import(file);packages.Clear();packages.UnionWith(ids);Render();
        },false));
        var export=Btn(T("Экспорт","Export"),delegate{
            string file=Browse(true,"wsm-apps");if(file!=null)SoftwareEngine.Export(file,Ordered(SoftwareEngine.Ids,packages));
        },false);
        tools.Children.Add(export);requiresSelection.Add(export);
        tools.Children.Add(Btn(T("История WinGet","WinGet history"),delegate{
            bool english=en;RunRead("software-history",T("История WinGet","WinGet history"),()=>SoftwareEngine.History(english));
        },false));
        tools.Children.Add(Btn(T("Набор разработчика","Developer tools"),delegate{
            packages.UnionWith(SoftwareEngine.DeveloperPreset());Render();
        },false));
        tools.Children.Add(Btn(T("Проверить среду","Check environment"),delegate{
            bool english=en;RunRead("developer-software",T("Среда разработки","Developer environment"),()=>DeveloperEnvironment.Report(english));
        },false));
        body.Children.Add(tools);AddReadStatus();
        var results=Txt("",13,Muted,true);results.Margin=new Thickness(0,10,0,10);body.Children.Add(results);
        var list=new UniformGrid{Columns=2,Margin=new Thickness(0,0,-10,0)};
        list.SizeChanged+=delegate{int cols=list.ActualWidth>=900?3:list.ActualWidth>=580?2:1;if(list.Columns!=cols)list.Columns=cols;};
        body.Children.Add(list);
        var cards=new Dictionary<string,Border>();
        Action refresh=delegate{
            string query=find.Text.Trim();
            hint.Visibility=find.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            int visible=0,hiddenSelected=0;
            foreach(var item in cards){
                string id=item.Key;
                bool active=packages.Contains(id);
                bool show=(only.IsChecked!=true || active) &&
                    (id+" "+SoftwareEngine.Label(id,en)+" "+SoftwareEngine.Category(id,en)).IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
                item.Value.Visibility=show?Visibility.Visible:Visibility.Collapsed;
                item.Value.Background=active?Tint:Card;
                item.Value.BorderBrush=active?Accent:Line;
                if(show)visible++;else if(active)hiddenSelected++;
            }
            selection.Text=T("Выбрано ","Selected ")+packages.Count;
            foreach(var button in requiresSelection)button.IsEnabled=packages.Count>0;
            results.Text=visible==0?T("Нет совпадений. Измените запрос или фильтр.","No results. Change the search or filter."):
                T("Показано ","Showing ")+visible+T(" из "," of ")+cards.Count;
            summary.Text=packages.Count==0?T("Отметьте программы, чтобы выбрать действие.","Select apps to enable actions."):
                (hiddenSelected>0?T("Включая скрытые фильтром программы (","Includes filtered apps (")+hiddenSelected+"). ":"")+
                String.Join("  ·  ",Ordered(SoftwareEngine.Ids,packages).Select(x=>SoftwareEngine.Label(x,en)));
        };
        find.PreviewKeyDown+=delegate(object sender,System.Windows.Input.KeyEventArgs e){
            if(e.Key==System.Windows.Input.Key.Escape){find.Clear();e.Handled=true;}
        };
        foreach(string id in SoftwareEngine.Ids){
            string label=SoftwareEngine.Label(id,en),detail=SoftwareEngine.Detail(id,en);
            var info=new DockPanel();
            var mark=Txt(PackageMark(id),19,Accent,false);
            mark.FontFamily=new FontFamily("Segoe MDL2 Assets");
            var tile=new Border{Width=38,Height=38,CornerRadius=new CornerRadius(8),Background=Bg,
                Margin=new Thickness(10,0,10,0),Child=mark};
            mark.HorizontalAlignment=HorizontalAlignment.Center;
            info.Children.Add(tile);
            var names=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            names.Children.Add(Txt(label,14,Fg,true));
            names.Children.Add(Txt(SoftwareEngine.Category(id,en),12,Muted,false));info.Children.Add(names);
            var check=new CheckBox{Tag=id,Content=info,IsChecked=packages.Contains(id),Foreground=Fg,
                VerticalContentAlignment=VerticalAlignment.Center,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Padding=Pad(10,12),Cursor=System.Windows.Input.Cursors.Hand,ToolTip=id+(String.IsNullOrEmpty(detail)?"":"\n"+detail)};
            AutomationProperties.SetName(check,label);AutomationProperties.SetHelpText(check,(string)check.ToolTip);
            check.Checked+=delegate{packages.Add(id);refresh();};
            check.Unchecked+=delegate{packages.Remove(id);refresh();};
            var card=Surface(check);card.Padding=new Thickness(12,0,0,0);card.Margin=new Thickness(0,0,10,10);
            cards.Add(id,card);list.Children.Add(card);
        }
        only.Checked+=delegate{refresh();};only.Unchecked+=delegate{refresh();};
        find.TextChanged+=delegate{refresh();};refresh();
    }
    private void PreviewPackages(string op,string label){
        string[] ids=Ordered(SoftwareEngine.Ids,packages);
        if(!EnsureSelected(ids))return;
        string summary=label+" ("+ids.Length+")\n\n"+String.Join("\n",ids.Select(id=>SoftwareEngine.Label(id,en)+"  •  "+id))+
            "\n\n"+T("Установщики могут запросить права администратора. Действуют условия издателей.",
                "Installers may request administrator privileges. Publisher terms apply.");
        if(op=="uninstall")summary+="\n"+T("Удаление может затронуть данные программы. Автоматический откат недоступен.",
            "Removal can affect application data. Automatic rollback is unavailable.");
        if(PreviewConfirm(label,summary,label))RunPackageQueue(ids,op,label);
    }
    private void RunPackageQueue(string[] ids,string op,string label){
        if(busy)return;
        bool english=en,finished=false,started=false;
        string report=null;
        var panel=new StackPanel{Margin=new Thickness(22)};
        var dialog=new Window{Owner=this,Title=label+" · WinGet",Width=480,SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=Bg,Foreground=Fg,FontFamily=FontFamily,Content=panel};
        var currentApp=Txt(label,21,Fg,true);
        var bar=new ProgressBar{Maximum=ids.Length,Minimum=0,Height=6,Foreground=Accent,Background=Line,Margin=Pad(0,15)};
        var status=Txt(T("Ожидайте запуска WinGet.","Waiting for WinGet."),14,Muted,false);
        var stop=new Button{Content=T("Остановить после текущей","Stop after current app"),
            Style=(Style)Resources["button"],Padding=Pad(12,8),Margin=new Thickness(0,18,0,0),
            Background=Card,Foreground=Fg,BorderBrush=Line,HorizontalAlignment=HorizontalAlignment.Left,
            Visibility=ids.Length>1?Visibility.Visible:Visibility.Collapsed};
        panel.Children.Add(currentApp);panel.Children.Add(bar);panel.Children.Add(status);panel.Children.Add(stop);
        using(var cancel=new CancellationTokenSource()){
            Action request=delegate{
                cancel.Cancel();stop.IsEnabled=false;
                status.Text=T("Ожидаем завершения текущей операции. Остальные программы будут пропущены.",
                    "Waiting for the current operation. Remaining apps will be skipped.");
            };
            stop.Click+=delegate{request();};
            dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e){
                if(!finished){e.Cancel=true;request();}
            };
            dialog.ContentRendered+=async delegate{
                if(started)return;
                started=true;
                try{
                    report=await Task.Run(()=>SoftwareEngine.RunPackages(ids,op,english,SoftwareEngine.HistoryDirectory,
                        SystemEngine.ExecutePackage,cancel.Token,(index,id)=>dialog.Dispatcher.Invoke(new Action(delegate{
                            currentApp.Text=SoftwareEngine.Label(id,english);
                            bar.Value=index;
                            stop.IsEnabled=!cancel.IsCancellationRequested && index+1<ids.Length;
                            if(!cancel.IsCancellationRequested)status.Text=(index+1)+T(" из "," of ")+ids.Length+"  ·  "+id;
                        }))));
                }catch(Exception ex){report=ex.GetBaseException().Message;}
                finally{finished=true;dialog.Close();}
            };
            busy=true;
            try{dialog.ShowDialog();}finally{busy=false;}
        }
        cache.Clear();ResetHomeAssessment();reads.Remove("software-history");Render();
        if(report!=null)ReportDialog(label,report);
    }
}
}
