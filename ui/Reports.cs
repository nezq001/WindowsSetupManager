using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Wsm {
public partial class Shell {
    private sealed class ReadJob { public string Title,Page,Result; public bool Done; }
    private readonly Dictionary<string,ReadJob> reads=new Dictionary<string,ReadJob>();
    private bool closed;
    private async void LoadActions(Panel bar,string section,int token){
        bool english=en;
        try {
            var actions=await Task.Run(()=>SystemEngine.Actions(section,english));
            if(token!=revision || closed)return;
            foreach(var a in actions){
                SystemAction action=a;var button=Btn(a.Title,()=>ConfirmAction(action),false);
                button.IsEnabled=!reads.ContainsKey(a.Id)||reads[a.Id].Done;
                bar.Children.Add(button);
            }
        } catch(Exception e){if(token==revision&&!closed)bar.Children.Add(Txt(e.GetBaseException().Message,13,Muted,false));}
    }
    private async void RunRead(string id,string title,Func<string> collect){
        if(reads.ContainsKey(id)&&!reads[id].Done)return;
        var job=new ReadJob{Page=current,Title=title};reads[id]=job;Render();
        try{job.Result=await Task.Run(collect);}catch(Exception e){job.Result=e.GetBaseException().Message;}
        job.Done=true;
        if(!closed && !busy && current==job.Page && String.IsNullOrWhiteSpace(search.Text))Render();
    }
    private void AddReadStatus(){
        foreach(var item in reads.Values.Where(x=>x.Page==current)){
            var row=new StackPanel();row.Children.Add(Txt(item.Title,15,Fg,true));
            if(item.Done){
                var b=Btn(T("Посмотреть результат","View result"),()=>ReportDialog(item.Title,item.Result),false);b.Margin=new Thickness(0,8,0,0);b.HorizontalAlignment=HorizontalAlignment.Left;row.Children.Add(b);
            } else{
                var note=Txt(T("Выполняется. Можно перейти в другой раздел.","In progress. You can continue using other pages."),13,Muted,false);note.Margin=Pad(0,7);row.Children.Add(note);
                row.Children.Add(new ProgressBar{IsIndeterminate=true,Height=3,Foreground=Accent});
            }
            body.Children.Add(Surface(row));
        }
    }
    private void ReportCards(string report){
        int i=0;
        UniformGrid tiles=null;
        if(current=="home"){
            tiles=new UniformGrid{Columns=2,Margin=new Thickness(0,0,-8,0)};body.Children.Add(tiles);
        }
        foreach(var group in (report??"").Replace("\r","").Split(new[]{"\n\n"},StringSplitOptions.RemoveEmptyEntries)){
            var lines=group.Trim().Split('\n');if(lines[0]=="")continue;
            var s=new StackPanel();
            if(tiles!=null && i<6){

                string[] icons={"\uE950","\uE950","\uE7F4","\uE7F8","\uE964","\uE713"};
                var title=Txt(lines[0],14,Fg,true);
                // A constrained grid keeps translated headers within the tile.
                var head=new DockPanel();var mark=Glyph(icons[i],Accent,16);mark.Margin=new Thickness(0,0,9,0);
                DockPanel.SetDock(mark,Dock.Left);head.Children.Add(mark);head.Children.Add(title);s.Children.Add(head);
            } else {s.Children.Add(Txt(lines[0],16,Fg,true));}
            if(lines.Length>1) DetailLines(s,lines.Skip(1).ToArray());
            var card=Surface(s);
            if(tiles!=null && i<6){card.Margin=new Thickness(0,0,8,9);tiles.Children.Add(card);}else body.Children.Add(card);
            i++;
        }
        if(current=="home")ProfileMatches();
    }
    private void DetailLines(Panel panel,string[] rows){
        const int pageSize=18;int page=0;
        var text=new TextBox{IsReadOnly=true,Background=Brushes.Transparent,Foreground=Muted,BorderThickness=new Thickness(0),Padding=new Thickness(0),Margin=new Thickness(0,8,0,0),
            FontSize=13,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true};
        panel.Children.Add(text);
        if(rows.Length<=pageSize){text.Text=String.Join(Environment.NewLine,rows);return;}
        var bar=new WrapPanel{Margin=new Thickness(0,8,0,0)};panel.Children.Add(bar);
        var filter=new TextBox{Width=155,Padding=Pad(7,3),Margin=new Thickness(0,0,7,7),Background=Bg,Foreground=Fg,BorderBrush=Line,CaretBrush=Fg,
            ToolTip=T("Фильтр строк","Filter rows")};
        System.Windows.Automation.AutomationProperties.SetName(filter,(string)filter.ToolTip);
        var hint=Txt(T("Найти строку","Find a row"),12,Muted,false);hint.Margin=new Thickness(8,0,8,7);hint.IsHitTestVisible=false;
        var finder=new Grid();finder.Children.Add(filter);finder.Children.Add(hint);bar.Children.Add(finder);
        var note=Txt("",12,Muted,false);Action redraw=null;
        var back=Btn("‹",delegate{page--;redraw();},false);var next=Btn("›",delegate{page++;redraw();},false);
        System.Windows.Automation.AutomationProperties.SetName(back,T("Предыдущие строки","Previous rows"));System.Windows.Automation.AutomationProperties.SetName(next,T("Следующие строки","Next rows"));
        bar.Children.Add(back);bar.Children.Add(next);bar.Children.Add(note);
        redraw=delegate{
            string q=filter.Text.Trim();var hits=q.Length==0?rows:rows.Where(x=>x.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
            int pages=Math.Max(1,(hits.Length+pageSize-1)/pageSize);page=Math.Min(Math.Max(0,page),pages-1);
            text.Text=hits.Length==0?T("Совпадений нет.","No matches."):String.Join(Environment.NewLine,hits.Skip(page*pageSize).Take(pageSize));
            note.Text=hits.Length==0?"":(page*pageSize+1)+"–"+Math.Min((page+1)*pageSize,hits.Length)+" / "+hits.Length;
            back.IsEnabled=page>0;next.IsEnabled=page+1<pages;hint.Visibility=filter.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        };
        filter.TextChanged+=delegate{page=0;redraw();};redraw();
    }
    private void ProfileMatches(){
        var state=new Dictionary<string,bool>();
        foreach(string key in ProfileEngine.Keys)try{state[key]=ProfileEngine.Current(key,en)==ProfileEngine.Target(key,en);}catch(Exception){state[key]=false;}
        var matches=new List<string>();
        foreach(string p in new[]{"Gaming","Work","Developer","Balanced"})if(ProfileEngine.Preset(p).All(k=>state[k]))matches.Add(PresetLabel(p));
        try{foreach(var p in ProfileLibrary.List())if(p.Settings.All(k=>state[k]))matches.Add(p.Name);}catch(Exception){}
        var card=new StackPanel();card.Children.Add(Txt(T("Соответствие профилям","Matching profiles"),16,Fg,true));
        card.Children.Add(Txt(matches.Count>0?String.Join(" · ",matches):T("Полное совпадение с шаблонами не подтверждено.","No full preset match confirmed."),13,Muted,false));
        body.Children.Add(Surface(card));
    }
}
}
