using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace Wsm {
public static class Desktop {
    [STAThread] public static void Main() { new Application().Run(new Shell()); }
}

public partial class Shell : Window {
    private sealed class Page {
        public string Id, Ru, En, Glyph; public int Group;
        public Page(string id,string ru,string en,string glyph,int group) {Id=id;Ru=ru;En=en;Glyph=glyph;Group=group;}
    }
    private readonly Page[] pages={
        new Page("home","Обзор системы","System overview","\uE80F",0),
        new Page("drivers","Драйверы","Drivers","\uE950",0),
        new Page("diagnostics","Диагностика","Diagnostics","\uE9D9",0),
        new Page("storage","Накопители","Storage","\uEDA2",0),
        new Page("network","Сеть","Network","\uE701",0),
        new Page("security","Безопасность","Security","\uEA18",0),
        new Page("profiles","Профили","Profiles","\uE8FD",1),
        new Page("optimization","Оптимизация","Optimization","\uE90F",1),
        new Page("tweaks","Настройки Windows","Windows tweaks","\uE9E9",1),
        new Page("apps","Приложения","Installed apps","\uE71D",1),
        new Page("software","Установка программ","Software center","\uE896",1),
        new Page("startup","Автозагрузка","Startup","\uE945",1),
        new Page("services","Службы","Services","\uE90F",1),
        new Page("privacy","Конфиденциальность","Privacy","\uE72E",1),
        new Page("repair","Обслуживание","Repair","\uE90F",2),
        new Page("recovery","Восстановление","Recovery","\uE777",2),
        new Page("settings","Параметры WSM","Preferences","\uE713",2)
    };
    private string current="home";
    private bool en,light,busy;
    private string navPage="";
    private readonly Dictionary<string,Brush> palette=new Dictionary<string,Brush>();
    private readonly Dictionary<string,System.Threading.CancellationTokenSource> cancellation=new Dictionary<string,System.Threading.CancellationTokenSource>();
    private int revision;
    private StackPanel nav,body; private TextBox search;
    private ScrollViewer scroll; private TextBlock crumb; private ProgressBar progress;
    private readonly Dictionary<string,Task<string>> pending=new Dictionary<string,Task<string>>();
    private readonly Dictionary<string,string> cache=new Dictionary<string,string>();
    private readonly Dictionary<string,DateTime> dates=new Dictionary<string,DateTime>();
    private const string PrefKey=@"Software\WindowsSetupManager\UI";
    public Shell() {
        // The first inventory starts before Application.Run installs a dispatcher context.
        System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(Dispatcher));
        Title="Windows Setup Manager";Width=1180;Height=800;MinWidth=810;MinHeight=520;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;FontFamily=new FontFamily("Segoe UI");UseLayoutRounding=true;
        try { using(var k=Registry.CurrentUser.OpenSubKey(PrefKey)) if(k!=null) {
            en=Equals(k.GetValue("Language"),"en"); light=Equals(k.GetValue("Theme"),"light");
        }} catch(System.Security.SecurityException) {}
        Build();
        Closed+=delegate{closed=true;foreach(var c in cancellation.Values)c.Cancel();};
        PreviewKeyDown+=delegate(object s,KeyEventArgs e){
            if(e.Key==Key.K && Keyboard.Modifiers==ModifierKeys.Control){search.Focus();search.SelectAll();e.Handled=true;}
            if(e.Key==Key.Escape && search.IsKeyboardFocusWithin){search.Clear();e.Handled=true;}
        };
        Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){if(busy){e.Cancel=true;MessageBox.Show(this,T("Дождитесь завершения операции.","Wait for the operation to finish."),Title);}};
    }
    private string T(string ru,string eng){return en?eng:ru;}
    private string Label(Page p){return T(p.Ru,p.En);}
    private Brush C(string dark,string pale){string key=light?pale:dark;Brush b;if(!palette.TryGetValue(key,out b)){b=(SolidColorBrush)new BrushConverter().ConvertFromString(key);b.Freeze();palette.Add(key,b);}return b;}
    private Brush Bg{get{return C("#15191E","#F4F6F8");}}
    private Brush Rail{get{return C("#101317","#FFFFFF");}}
    private Brush Card{get{return C("#1C2229","#FFFFFF");}}
    private Brush Line{get{return C("#343E49","#D5DCE2");}}
    private Brush Fg{get{return C("#F1F4F7","#18232B");}}
    private Brush Muted{get{return C("#B2BFCB","#50616D");}}
    private Brush Accent{get{return C("#87DFCB","#006A55");}}
    private Brush Tint{get{return C("#203930","#D8F0E8");}}
    private static Thickness Pad(double x,double y){return new Thickness(x,y,x,y);}
    private TextBlock Txt(string value,double size,Brush color,bool bold){return new TextBlock{Text=value,FontSize=size,Foreground=color,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};}
    private TextBlock Glyph(string value,Brush color,int size){var t=Txt(value,size,color,false);t.FontFamily=new FontFamily("Segoe MDL2 Assets");return t;}
    private Button Btn(string name,Action action,bool primary){
        var b=new Button{Content=name,Style=(Style)Resources["button"],Padding=Pad(12,7),Margin=new Thickness(0,0,7,7),MinHeight=32,Cursor=Cursors.Hand,
            Background=primary?Tint:Card,Foreground=primary?Accent:Fg,BorderBrush=primary?Accent:Line,HorizontalContentAlignment=HorizontalAlignment.Center};
        AutomationProperties.SetName(b,name);b.Click+=delegate{if(!busy)try{action();}catch(Exception e){Error(e);}};return b;
    }
    private void Error(Exception e){MessageBox.Show(this,e.GetBaseException().Message,Title,MessageBoxButton.OK,MessageBoxImage.Warning);}
    private Border Surface(UIElement child){return new Border{Child=child,Background=Card,BorderBrush=Line,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Padding=Pad(16,13),Margin=new Thickness(0,0,0,12)};}
    private void Heading(string title,string detail){
        body.Children.Add(Txt(title,30,Fg,true));if(!String.IsNullOrEmpty(detail)){var t=Txt(detail,13,Muted,false);t.Margin=new Thickness(1,6,0,0);body.Children.Add(t);}
        body.Children.Add(new Border{Height=18});
    }
    private void Build(){
        Background=Bg;Foreground=Fg;navPage="";
        Resources["button"]=(Style)XamlReader.Parse(@"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'><Border x:Name='frame' CornerRadius='5' BorderThickness='1' BorderBrush='{TemplateBinding BorderBrush}' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'><ContentPresenter VerticalAlignment='Center' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}'/></Border><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='frame' Property='BorderBrush' Value='#699D92'/></Trigger><Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='frame' Property='BorderBrush' Value='#4EB39B'/></Trigger><Trigger Property='IsPressed' Value='True'><Setter TargetName='frame' Property='Opacity' Value='0.7'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>");
        var grid=new Grid();grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(218)});grid.ColumnDefinitions.Add(new ColumnDefinition());Content=grid;
        var side=new DockPanel{Background=Rail};grid.Children.Add(new Border{Child=side,BorderThickness=new Thickness(0,0,1,0),BorderBrush=Line});
        var identity=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(17,17,7,20)};
        var icon=Glyph("\uE977",Accent,22);icon.HorizontalAlignment=HorizontalAlignment.Center;
        identity.Children.Add(new Border{Background=Tint,CornerRadius=new CornerRadius(8),Width=40,Height=40,Child=icon});
        var brand=new StackPanel{Margin=new Thickness(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};brand.Children.Add(Txt("Windows Setup",15,Fg,true));brand.Children.Add(Txt("Manager",12,Muted,false));identity.Children.Add(brand);
        DockPanel.SetDock(identity,Dock.Top);side.Children.Add(identity);
        nav=new StackPanel{Margin=Pad(10,0)};side.Children.Add(new ScrollViewer{Content=nav,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var main=new DockPanel();Grid.SetColumn(main,1);grid.Children.Add(main);
        var bar=new DockPanel{Margin=Pad(24,12)};search=new TextBox{Width=215,FontSize=13,Padding=Pad(9,6),Foreground=Fg,Background=Card,BorderBrush=Line,CaretBrush=Fg};
        AutomationProperties.SetName(search,T("Поиск разделов и настроек","Find pages and settings"));var sg=new Grid();sg.Children.Add(search);
        var hint=Txt(T("Поиск   ·   Ctrl K","Search   ·   Ctrl K"),13,Muted,false);hint.Margin=Pad(11,2);hint.IsHitTestVisible=false;sg.Children.Add(hint);
        search.TextChanged+=delegate{hint.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;if(!busy)Render();};
        DockPanel.SetDock(sg,Dock.Right);bar.Children.Add(sg);crumb=Txt("",13,Muted,false);bar.Children.Add(crumb);
        var header=new Border{Child=bar,BorderThickness=new Thickness(0,0,0,1),BorderBrush=Line};DockPanel.SetDock(header,Dock.Top);main.Children.Add(header);
        progress=new ProgressBar{Height=3,IsIndeterminate=true,Foreground=Accent,Visibility=Visibility.Hidden};DockPanel.SetDock(progress,Dock.Top);main.Children.Add(progress);
        body=new StackPanel{Margin=new Thickness(26,20,26,30),MaxWidth=1500};scroll=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};main.Children.Add(scroll);Render();
    }
    private void Navigation(){
        if(navPage==current)return;navPage=current;nav.Children.Clear();var groups=new[]{T("Система","System"),T("Конфигурация","Configuration"),T("Инструменты","Tools")};
        for(int i=0;i<3;i++){
            var label=Txt(groups[i].ToUpperInvariant(),10,Muted,true);label.Margin=new Thickness(10,i==0?0:10,0,5);nav.Children.Add(label);
            foreach(var p in pages.Where(x=>x.Group==i)){
                bool active=current==p.Id;var b=Btn(Label(p),delegate{Go(p.Id);},false);
                b.HorizontalContentAlignment=HorizontalAlignment.Stretch;b.Padding=Pad(10,5);b.Margin=new Thickness(0,0,0,2);
                b.Background=active?Tint:Rail;b.BorderBrush=active?Tint:Rail;
                var row=new StackPanel{Orientation=Orientation.Horizontal};row.Children.Add(Glyph(p.Glyph,active?Accent:Muted,15));
                var name=Txt(Label(p),13,active?Accent:Fg,active);name.Margin=new Thickness(12,0,0,0);row.Children.Add(name);b.Content=row;nav.Children.Add(b);
            }
        }
    }
    private void Go(string id){current=id;if(search.Text.Length>0)search.Clear();else Render();scroll.ScrollToTop();}
    private string CacheKey(){return current+(en?"/en":"/ru");}
    private void Render(){
        revision++;body.Children.Clear();progress.Visibility=Visibility.Hidden;Navigation();
        var page=pages.First(p=>p.Id==current);crumb.Text="WSM   /   "+Label(page);
        if(!String.IsNullOrWhiteSpace(search.Text)){SearchResults(search.Text.Trim());return;}
        if(current=="settings"){Preferences();return;}
        if(RenderConfiguration(current))return;
        Heading(Label(page),current=="home"?Environment.MachineName:null);
        if(current=="drivers"){DriverPanel();AddReadStatus();return;}
        var actions=new WrapPanel();body.Children.Add(actions);
        actions.Children.Add(Btn(T("Обновить","Refresh"),delegate{cache.Remove(CacheKey());if(current=="drivers")ResetDriverPanel();Render();},true));
        if(current=="home")foreach(var id in new[]{"drivers","profiles","recovery"}){var p=pages.First(x=>x.Id==id);actions.Children.Add(Btn(Label(p)+"  ›",delegate{Go(p.Id);},false));}
        LoadActions(actions,current,revision);
        AddSettingsLink(actions); AddReadStatus();
        if(cache.ContainsKey(CacheKey()))ShowReport(cache[CacheKey()],dates[CacheKey()]);else LoadReport(revision,CacheKey(),current,en);
    }
    private async void LoadReport(int token,string key,string section,bool english){
        progress.Visibility=Visibility.Visible;body.Children.Add(Txt(T("Чтение данных Windows…","Reading Windows data…"),14,Muted,false));
        Task<string> work;
        if(!pending.TryGetValue(key,out work)){var cancel=new System.Threading.CancellationTokenSource();cancellation[key]=cancel;work=Task.Run(()=>SystemEngine.Read(section,english,cancel.Token));pending[key]=work;}
        var stop=Btn(T("Отменить сканирование","Cancel scan"),delegate{System.Threading.CancellationTokenSource c;if(cancellation.TryGetValue(key,out c))c.Cancel();},false);
        stop.HorizontalAlignment=HorizontalAlignment.Left;stop.Margin=new Thickness(0,8,0,0);body.Children.Add(stop);
        try{cache[key]=await work;dates[key]=DateTime.Now;if(token==revision && !closed)Render();}
        catch(Exception e){if(token==revision && !closed){progress.Visibility=Visibility.Hidden;body.Children.Remove(stop);body.Children.RemoveAt(body.Children.Count-1);string message=e is OperationCanceledException?T("Сканирование отменено.","Scan cancelled."):e.GetBaseException().Message;body.Children.Add(Txt(message,14,Muted,false));}}
        finally{if(pending.ContainsKey(key) && Object.ReferenceEquals(pending[key],work)){pending.Remove(key);cancellation[key].Dispose();cancellation.Remove(key);}}
    }
    private void ShowReport(string report,DateTime stamp){
        var date=Txt(T("Последняя проверка","Last checked")+"   "+stamp.ToString("HH:mm:ss"),12,Muted,false);date.Margin=new Thickness(1,5,0,12);body.Children.Add(date);
        ReportCards(report);
    }
    private void ConfirmAction(SystemAction action){
        string detail=action.Detail+(action.Elevated?Environment.NewLine+T("Windows запросит права администратора.","Windows will request administrator approval."):"");
        if(!Confirm(action.Title,detail))return;if(action.Id.StartsWith("stage.",StringComparison.Ordinal))ResetDriverPanel();bool english=en;if(action.Id=="scan-drivers" || action.Id=="scan-updates" || action.Id=="trim-status"){RunRead(action.Id,action.Title,()=>SystemEngine.Run(action.Id,english));return;}RunAction(action.Title,()=>SystemEngine.Run(action.Id,english));
    }
    private bool Confirm(string title,string detail){return MessageBox.Show(this,detail,title,MessageBoxButton.OKCancel,MessageBoxImage.Information,MessageBoxResult.Cancel)==MessageBoxResult.OK;}
    private async void RunAction(string title,Func<string> operation){
        busy=true;IsEnabled=false;progress.Visibility=Visibility.Visible;string result;
        try{result=await Task.Run(operation);}catch(Exception e){result=e.GetBaseException().Message;}
        finally{IsEnabled=true;busy=false;progress.Visibility=Visibility.Hidden;}
        cache.Clear();Render();ReportDialog(title,result);
    }
    private void ReportDialog(string title,string report){
        var dialog=new Window{Owner=this,Title=title,Width=Math.Min(740,Width-54),Height=Math.Min(560,Height-48),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=Bg,Foreground=Fg,FontFamily=FontFamily,Content=new TextBox{Text=report,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Background=Card,Foreground=Fg,BorderThickness=new Thickness(0),Padding=new Thickness(18)}};
        dialog.ShowDialog();
    }
    private void SearchResults(string query){
        Heading(T("Результаты поиска","Search results"),query);
        var words=query.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);
        var results=pages.Where(p=>words.All(w=>(p.Ru+" "+p.En+" "+p.Id).IndexOf(w,StringComparison.OrdinalIgnoreCase)>=0)).ToList();
        foreach(var p in results)body.Children.Add(Btn(Label(p),delegate{Go(p.Id);},false));
        int settings=AddConfigurationSearch(query);if(results.Count+settings==0)body.Children.Add(Txt(T("Совпадений нет.","No matches."),14,Muted,false));
    }
    private void AddSettingsLink(Panel actions){
        var uris=new Dictionary<string,string>{{"drivers","ms-settings:windowsupdate-optionalupdates"},{"apps","ms-settings:appsfeatures"},
            {"startup","ms-settings:startupapps"},{"network","ms-settings:network-status"},{"storage","ms-settings:storagesense"},
            {"security","ms-settings:windowsdefender"},{"privacy","ms-settings:privacy"},{"repair","ms-settings:recovery"}};
        string uri;if(!uris.TryGetValue(current,out uri))return;
        actions.Children.Add(Btn(T("Параметры Windows","Windows Settings")+"  ↗",delegate{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri){UseShellExecute=true});},false));
    }
    private void Preferences(){
        Heading(T("Параметры приложения","Preferences"),null);
        var stack=new StackPanel();stack.Children.Add(Txt(T("Оформление","Appearance"),16,Fg,true));
        var row=new WrapPanel{Margin=new Thickness(0,10,0,0)};stack.Children.Add(row);
        row.Children.Add(Btn(T("Тёмная","Dark"),delegate{SavePrefs(en,false);},!light));row.Children.Add(Btn(T("Светлая","Light"),delegate{SavePrefs(en,true);},light));body.Children.Add(Surface(stack));
        stack=new StackPanel();stack.Children.Add(Txt(T("Язык интерфейса","Display language"),16,Fg,true));row=new WrapPanel{Margin=new Thickness(0,10,0,0)};stack.Children.Add(row);
        row.Children.Add(Btn("Русский",delegate{SavePrefs(false,light);},!en));row.Children.Add(Btn("English",delegate{SavePrefs(true,light);},en));body.Children.Add(Surface(stack));
        body.Children.Add(Btn(T("Проверить обновления WSM","Check for WSM updates"),delegate{bool english=en;RunRead("release",T("Обновления WSM","WSM updates"),()=>ReleaseEngine.Check(english));},false));AddReadStatus();
    }
    private void SavePrefs(bool english,bool pale){
        using(var k=Registry.CurrentUser.CreateSubKey(PrefKey)){k.SetValue("Language",english?"en":"ru");k.SetValue("Theme",pale?"light":"dark");}
        en=english;light=pale;Build();
    }
}
}
