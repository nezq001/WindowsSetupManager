using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Wsm {
public partial class Shell {
    private readonly HashSet<string> chosen=new HashSet<string>();
    private readonly HashSet<string> packages=new HashSet<string>();
    private string preset="";
    private string focusSetting;
    private static string[] Ordered(IEnumerable<string> catalog,HashSet<string> selection){return catalog.Where(selection.Contains).ToArray();}
    private bool RenderConfiguration(string page){
        if(page=="software"){Software();return true;}
        if(page=="recovery"){Recovery();return true;}
        if(page!="tweaks" && page!="optimization" && page!="profiles")return false;
        Heading(Label(pages.First(p=>p.Id==page)),T("Выберите изменения и проверьте текущие значения перед применением.","Select changes and review current values before applying."));
        if(page!="tweaks"){
            var bar=new WrapPanel();body.Children.Add(bar);
            foreach(var name in new[]{"Gaming","Work","Developer","Balanced"}){
                var label=name=="Gaming"?T("Игры",name):name=="Work"?T("Работа",name):name=="Developer"?T("Разработка",name):T("Баланс",name);
                bar.Children.Add(Btn(label,delegate{chosen.Clear();chosen.UnionWith(ProfileEngine.Preset(name));preset=name;Render();},preset==name));
            }
        }
        var blocked=new HashSet<string>();var ops=new WrapPanel();
        ops.Children.Add(Btn(T("Просмотр изменений","Review changes"),delegate{
            var keys=Ordered(ProfileEngine.Keys,chosen).Where(k=>!blocked.Contains(k)).ToArray();if(!EnsureSelected(keys))return;
            bool english=en;string title=T("Применить выбранные настройки?","Apply selected settings?");
            string details=ProfileEngine.Preview(keys,english);var skipped=chosen.Where(blocked.Contains).ToArray();if(skipped.Length>0)details+="\n\n"+T("Пропущены несовместимые настройки","Skipped incompatible settings")+"\n"+String.Join("\n",skipped.Select(k=>ProfileEngine.Label(k,english)));
            if(PreviewConfirm(title,details,T("Применить","Apply")))RunAction(title,()=>ProfileEngine.Apply(keys,english));
        },true));
        ops.Children.Add(Btn(T("Импорт профиля","Import profile"),delegate{
            string file=Browse(false,"wsm-profile");if(file==null)return;
            var keys=ProfileEngine.Import(file);chosen.Clear();chosen.UnionWith(keys);preset="";Render();
        },false));
        ops.Children.Add(Btn(T("Сохранить профиль","Save profile"),delegate{
            var keys=Ordered(ProfileEngine.Keys,chosen);if(!EnsureSelected(keys))return;
            string file=Browse(true,"wsm-profile");if(file!=null)ProfileEngine.Export(file,keys);
        },false));body.Children.Add(ops);
        foreach(string k in ProfileEngine.Keys){
            string key=k;var s=new StackPanel();
            var check=new CheckBox{Foreground=Fg,IsChecked=chosen.Contains(key),Content=Txt(ProfileEngine.Label(key,en),16,Fg,true)};
            check.Checked+=delegate{chosen.Add(key);if(preset!=""){preset="";Render();}};
            check.Unchecked+=delegate{chosen.Remove(key);if(preset!=""){preset="";Render();}};s.Children.Add(check);
            var description=Txt(ProfileEngine.Detail(key,en),13,Muted,false);description.Margin=Pad(0,7);s.Children.Add(description);
            try {s.Children.Add(Txt(T("Сейчас → Цель","Current → Target")+"   "+ProfileEngine.Current(key,en)+" → "+ProfileEngine.Target(key,en),13,Accent,true));}
            catch(Exception e){blocked.Add(key);check.IsEnabled=false;s.Children.Add(Txt(T("Недоступно","Unavailable")+" · "+e.GetBaseException().Message,13,Muted,false));}
            var card=Surface(s);body.Children.Add(card);
            if(key==focusSetting){card.BorderBrush=Accent;focusSetting=null;Dispatcher.BeginInvoke(new Action(()=>card.BringIntoView()));}
        }
        return true;
    }
    private int AddConfigurationSearch(string text){
        int count=0;
        foreach(string k in ProfileEngine.Keys){
            string key=k,data=key+" "+ProfileEngine.Label(key,true)+" "+ProfileEngine.Label(key,false)+" "+ProfileEngine.Detail(key,en);
            if(data.IndexOf(text,StringComparison.OrdinalIgnoreCase)<0)continue;count++;
            body.Children.Add(Btn(ProfileEngine.Label(key,en),delegate{focusSetting=key;Go("tweaks");},false));
        }
        return count;
    }
    private string Browse(bool save,string stem){
        FileDialog dialog=save?(FileDialog)new SaveFileDialog{FileName=stem+".json",OverwritePrompt=true}:new OpenFileDialog{CheckFileExists=true};
        dialog.Filter="JSON (*.json)|*.json";dialog.DefaultExt=".json";return dialog.ShowDialog(this)==true?dialog.FileName:null;
    }
    private bool EnsureSelected(string[] values){
        if(values.Length>0)return true;MessageBox.Show(this,T("Выберите хотя бы один элемент.","Select at least one item."),Title);return false;
    }
    private bool PreviewConfirm(string title,string detail,string accept){
        var dialog=new Window{Owner=this,Title=title,Width=Math.Min(730,Width-60),Height=Math.Min(560,Height-70),Background=Bg,Foreground=Fg,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,FontFamily=FontFamily,MinWidth=450,MinHeight=320};
        var panel=new DockPanel{Margin=new Thickness(18)};dialog.Content=panel;
        var row=new WrapPanel{Margin=new Thickness(0,12,0,0),HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=Btn(T("Отмена","Cancel"),delegate{dialog.DialogResult=false;},false);cancel.IsCancel=true;row.Children.Add(cancel);
        row.Children.Add(Btn(accept,delegate{dialog.DialogResult=true;},true));DockPanel.SetDock(row,Dock.Bottom);panel.Children.Add(row);
        panel.Children.Add(new TextBox{Text=detail,IsReadOnly=true,Background=Card,Foreground=Fg,BorderBrush=Line,Padding=Pad(13,12),TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        return dialog.ShowDialog()==true;
    }
    private void Recovery(){
        Heading(T("Восстановление","Recovery"),T("История изменений, выполненных через профили WSM.","History of changes made with WSM profiles."));
        var row=new WrapPanel();body.Children.Add(row);bool english=en;
        row.Children.Add(Btn(T("Откатить последнее изменение","Undo latest transaction"),delegate{
            string title=T("Откат последней операции","Undo latest transaction");
            if(Confirm(title,T("Восстановить прежние значения последней операции профиля?","Restore the previous values from the latest profile transaction?")))RunAction(title,()=>ProfileEngine.Undo(english));
        },true));
        row.Children.Add(Btn(T("Обновить","Refresh"),Render,false));
        LoadActions(row,"recovery",revision);
        History(revision,english);
    }
    private async void History(int token,bool english){
        progress.Visibility=Visibility.Visible;
        try{
            var history=await Task.Run(()=>new{Text=ProfileEngine.History(english),Keys=ProfileEngine.UndoableKeys()});
            if(token!=revision || closed)return;
            if(history.Keys.Length>0){
                var group=new StackPanel();group.Children.Add(Txt(T("Откат отдельных настроек","Undo individual settings"),16,Fg,true));
                var buttons=new WrapPanel{Margin=new Thickness(0,10,0,0)};group.Children.Add(buttons);
                foreach(var k in history.Keys){
                    string key=k;string label=ProfileEngine.Label(key,english);
                    buttons.Children.Add(Btn(label,delegate{
                        string title=T("Восстановить настройку?","Restore setting?");
                        if(Confirm(title,label+"\n"+T("Вернуть значение до последнего применения профиля?","Restore the value from before the last profile transaction?")))RunAction(title,()=>ProfileEngine.UndoOne(key,english));
                    },false));
                }
                body.Children.Add(Surface(group));
            }
            ShowReport(history.Text,DateTime.Now);
        }
        catch(Exception e){if(token==revision)body.Children.Add(Txt(e.GetBaseException().Message,14,Muted,false));}
        finally{if(token==revision)progress.Visibility=Visibility.Hidden;}
    }
    private void Software(){
        Heading(T("Установка программ","Software center"),T("Пакеты из каталога WinGet. Выберите программы и действие.","Packages from the WinGet catalog. Select apps and an action."));
        var row=new WrapPanel();body.Children.Add(row);
        foreach(string op in new[]{"install","upgrade","uninstall"}){
            string label=op=="install"?T("Установить","Install"):op=="upgrade"?T("Обновить","Upgrade"):T("Удалить","Uninstall");
            row.Children.Add(Btn(label,delegate{
                string[] ids=Ordered(SoftwareEngine.Ids,packages);if(!EnsureSelected(ids))return;bool english=en;
                string summary=label+"\n\n"+String.Join("\n",ids)+"\n\n"+T("Для пакетов действуют условия их издателей. Установщик может запросить права администратора.","Publisher terms apply. A package installer may request administrator privileges.");
                if(op=="uninstall")summary+="\n"+T("Удаление может затронуть данные программы. Автоматический откат недоступен.","Removal can affect application data. Automatic rollback is unavailable.");
                if(PreviewConfirm(label,summary,label))RunAction(label,()=>SoftwareEngine.Run(ids,op,english));
            },op=="install"));
        }
        row.Children.Add(Btn(T("Импорт списка","Import list"),delegate{
            string file=Browse(false,"wsm-apps");if(file==null)return;var ids=SoftwareEngine.Import(file);packages.Clear();packages.UnionWith(ids);Render();
        },false));
        row.Children.Add(Btn(T("Экспорт списка","Export list"),delegate{
            var ids=Ordered(SoftwareEngine.Ids,packages);if(!EnsureSelected(ids))return;
            string file=Browse(true,"wsm-apps");if(file!=null)SoftwareEngine.Export(file,ids);
        },false));
        foreach(var group in SoftwareEngine.Ids.GroupBy(id=>SoftwareEngine.Category(id,en))){
            var card=new StackPanel();card.Children.Add(Txt(group.Key,16,Fg,true));
            foreach(string id in group){
                var check=new CheckBox{Content=id,Foreground=Fg,Margin=new Thickness(0,9,0,0),IsChecked=packages.Contains(id)};
                check.Checked+=delegate{packages.Add(id);};check.Unchecked+=delegate{packages.Remove(id);};card.Children.Add(check);
            }
            body.Children.Add(Surface(card));
        }
    }
}
}
