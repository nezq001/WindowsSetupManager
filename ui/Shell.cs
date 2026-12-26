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
    [STAThread] public static void Main() {
        System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.Tls12;
        var app=new Application();
        var shell=new Shell();
        shell.ContentRendered+=shell.CheckAtStartup;
        app.Run(shell);
    }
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
        new Page("settings","Параметры Winluma","Preferences","\uE713",2)
    };
    private string current="home";
    private bool en,light,busy;
    private string navPage="";
    private bool compactRequested,compact,welcomed;
    private string welcomeScenario="Balanced";
    private ColumnDefinition navigationWidth;
    private FrameworkElement identityText;
    private Button navToggle;
    private TextBlock statusText,statusChip;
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
        Title=BrandDesign.Product;Width=1240;Height=820;MinWidth=810;MinHeight=520;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;FontFamily=new FontFamily("Segoe UI");UseLayoutRounding=true;
        try { using(var k=Registry.CurrentUser.OpenSubKey(PrefKey)) if(k!=null) {
            en=Equals(k.GetValue("Language"),"en"); light=Equals(k.GetValue("Theme"),"light");welcomed=Equals(k.GetValue("WelcomeCompleted"),1);
            string scenario=k.GetValue("PreferredScenario") as string;
            if(welcomed&&new[]{"Gaming","Work","Developer","Balanced"}.Contains(scenario)){welcomeScenario=scenario;chosen.UnionWith(ProfileEngine.Preset(scenario));preset=scenario;}
        }} catch(System.Security.SecurityException) {}
        Build();
        SizeChanged+=delegate{UpdateNavigationWidth();};
        Activated+=delegate{UpdateStatus();};Deactivated+=delegate{UpdateStatus();};
        Closed+=delegate{
            closed=true;
            CancelDriverSearch();
            CancelHomeAssessment();
            if(serviceReadCancellation!=null)serviceReadCancellation.Cancel();
            if(serviceRuntimeCancellation!=null)serviceRuntimeCancellation.Cancel();
            if(serviceEventCancellation!=null)serviceEventCancellation.Cancel();
            if(serviceRecoveryReviewCancellation!=null)serviceRecoveryReviewCancellation.Cancel();
            if(serviceTriggerCancellation!=null)serviceTriggerCancellation.Cancel();
            if(serviceFailureCancellation!=null)serviceFailureCancellation.Cancel();
            if(storageHealthCancellation!=null)storageHealthCancellation.Cancel();
            if(storageEventCancellation!=null)storageEventCancellation.Cancel();
            if(storageTrimCancellation!=null)storageTrimCancellation.Cancel();
            if(recoveryReadCancellation!=null)recoveryReadCancellation.Cancel();
            if(restorePointCancellation!=null)restorePointCancellation.Cancel();
            if(startupFolderCancellation!=null)startupFolderCancellation.Cancel();
            if(startupTaskCancellation!=null)startupTaskCancellation.Cancel();
            if(cleanupHistoryCancellation!=null)cleanupHistoryCancellation.Cancel();
            if(cleanupDestinationCancellation!=null)cleanupDestinationCancellation.Cancel();
            if(cleanupExclusionsCancellation!=null)cleanupExclusionsCancellation.Cancel();
            if(cleanupReleaseReviewCancellation!=null)cleanupReleaseReviewCancellation.Cancel();
            if(cleanupBatchCancellation!=null)cleanupBatchCancellation.Cancel();
            if(fileSystemCheckCancellation!=null)fileSystemCheckCancellation.Cancel();
            if(maintenanceVerificationCancellation!=null)maintenanceVerificationCancellation.Cancel();
            if(executableTrustCancellation!=null)executableTrustCancellation.Cancel();
            foreach(var c in cancellation.Values)c.Cancel();
        };
        PreviewKeyDown+=delegate(object s,KeyEventArgs e){
            if(e.Key==Key.F1&&Keyboard.Modifiers==ModifierKeys.None&&!busy){e.Handled=true;ShowPageHelp();return;}
            if(e.Key==Key.K && Keyboard.Modifiers==ModifierKeys.Control){search.Focus();search.SelectAll();e.Handled=true;}
            if(e.Key==Key.Escape && search.IsKeyboardFocusWithin){search.Clear();e.Handled=true;}
        };
        Closing+=delegate(object s,System.ComponentModel.CancelEventArgs e){
            if(maintenanceVerificationCancellation!=null){maintenanceVerificationCancellation.Cancel();UpdateMaintenanceVerificationProgress();e.Cancel=true;MessageBox.Show(this,T("Отмена запрошена. Дождитесь завершения диагностического вызова Windows.","Cancellation requested. Wait for the Windows diagnostic call to finish."),Title);}
            else if(busy){e.Cancel=true;MessageBox.Show(this,T("Дождитесь завершения операции.","Wait for the operation to finish."),Title);}
        };
    }
    private string T(string ru,string eng){return en?eng:ru;}
    private string Label(Page p){return T(p.Ru,p.En);}
    private Brush C(string dark,string pale){string key=light?pale:dark;Brush b;if(!palette.TryGetValue(key,out b)){b=(SolidColorBrush)new BrushConverter().ConvertFromString(key);b.Freeze();palette.Add(key,b);}return b;}
    private Brush Bg{get{return C(BrandDesign.DarkBackground,BrandDesign.LightBackground);}}
    private Brush Rail{get{return C(BrandDesign.DarkRail,BrandDesign.LightRail);}}
    private Brush Card{get{return C(BrandDesign.DarkCard,BrandDesign.LightCard);}}
    private Brush Line{get{return C(BrandDesign.DarkLine,BrandDesign.LightLine);}}
    private Brush Fg{get{return C(BrandDesign.DarkText,BrandDesign.LightText);}}
    private Brush Muted{get{return C(BrandDesign.DarkMuted,BrandDesign.LightMuted);}}
    private Brush Accent{get{return C(BrandDesign.DarkAccent,BrandDesign.LightAccent);}}
    private Brush Tint{get{return C(BrandDesign.DarkTint,BrandDesign.LightTint);}}
    private static Thickness Pad(double x,double y){return new Thickness(x,y,x,y);}
    private TextBlock Txt(string value,double size,Brush color,bool bold){return new TextBlock{Text=value,FontSize=size,Foreground=color,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};}
    private TextBlock Glyph(string value,Brush color,int size){var t=Txt(value,size,color,false);t.FontFamily=new FontFamily("Segoe MDL2 Assets");return t;}
    private Button Btn(string name,Action action,bool primary){
        var b=new Button{Content=name,Style=(Style)Resources["button"],Padding=Pad(12,7),Margin=new Thickness(0,0,7,7),MinHeight=32,Cursor=Cursors.Hand,
            Background=primary?Tint:Card,Foreground=primary?Accent:Fg,BorderBrush=primary?Accent:Line,HorizontalContentAlignment=HorizontalAlignment.Center};
        AutomationProperties.SetName(b,name);b.Click+=delegate{if(!busy)try{action();}catch(Exception e){Error(e);}};return b;
    }
    private void Error(Exception e){MessageBox.Show(this,e.GetBaseException().Message,Title,MessageBoxButton.OK,MessageBoxImage.Warning);}
    private Border Surface(UIElement child){return new Border{Child=child,Background=Card,BorderBrush=Line,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(BrandDesign.Radius),Padding=Pad(16,13),Margin=new Thickness(0,0,0,12)};}
    private void Heading(string title,string detail){
        body.Children.Add(Txt(title,30,Fg,true));if(!String.IsNullOrEmpty(detail)){var t=Txt(detail,13,Muted,false);t.Margin=new Thickness(1,6,0,0);body.Children.Add(t);}
        body.Children.Add(new Border{Height=18});
    }
    private void Build(){
        Background=Bg;Foreground=Fg;navPage="";
        Resources["button"]=BrandDesign.ButtonStyle();
        if(!SystemParameters.HighContrast)Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)]=BrandDesign.ScrollStyle(light);
        else Resources.Remove(typeof(System.Windows.Controls.Primitives.ScrollBar));
        var grid=new Grid{Background=Bg};navigationWidth=new ColumnDefinition{Width=new GridLength(BrandDesign.RailWidth)};grid.ColumnDefinitions.Add(navigationWidth);grid.ColumnDefinitions.Add(new ColumnDefinition());Content=grid;
        var side=new DockPanel{Background=Rail};grid.Children.Add(new Border{Child=side,BorderThickness=new Thickness(0,0,1,0),BorderBrush=Line});
        var identity=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(14,18,10,22)};
        identity.Children.Add(new Border{Background=Tint,CornerRadius=new CornerRadius(12),Width=40,Height=40,Child=BrandDesign.Mark(Accent,26)});
        var brand=new StackPanel{Margin=new Thickness(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};brand.Children.Add(Txt(BrandDesign.Product,17,Fg,true));brand.Children.Add(Txt(BrandDesign.Slogan,10,Muted,false));identity.Children.Add(brand);identityText=brand;
        DockPanel.SetDock(identity,Dock.Top);side.Children.Add(identity);
        navToggle=Btn(T("Свернуть меню","Collapse menu"),delegate{compactRequested=!compact;UpdateNavigationWidth();},false);
        navToggle.Margin=new Thickness(10,0,10,10);navToggle.Content=Glyph("\uE700",Muted,18);DockPanel.SetDock(navToggle,Dock.Bottom);side.Children.Add(navToggle);
        nav=new StackPanel{Margin=Pad(8,0)};side.Children.Add(new ScrollViewer{Content=nav,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        var main=new DockPanel();Grid.SetColumn(main,1);grid.Children.Add(main);
        var bar=new DockPanel{Margin=Pad(24,12)};search=new TextBox{Width=205,FontSize=13,Padding=Pad(9,6),Foreground=Fg,Background=Card,BorderBrush=Line,CaretBrush=Fg};
        AutomationProperties.SetName(search,T("Поиск разделов и настроек","Find pages and settings"));var sg=new Grid();sg.Children.Add(search);
        var hint=Txt(T("Поиск   ·   Ctrl K","Search   ·   Ctrl K"),13,Muted,false);hint.Margin=Pad(11,2);hint.IsHitTestVisible=false;sg.Children.Add(hint);
        search.TextChanged+=delegate{hint.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;if(!busy)Render();};
        var settings=Btn(T("Параметры приложения","Preferences"),()=>Go("settings"),false);settings.Content=Glyph("\uE713",Muted,17);settings.Margin=new Thickness(10,0,0,0);settings.Padding=Pad(9,6);DockPanel.SetDock(settings,Dock.Right);bar.Children.Add(settings);
        DockPanel.SetDock(sg,Dock.Right);bar.Children.Add(sg);
        statusChip=Txt("",12,Muted,false);statusChip.Margin=new Thickness(0,0,14,0);DockPanel.SetDock(statusChip,Dock.Right);bar.Children.Add(statusChip);
        crumb=Txt("",15,Fg,true);crumb.TextWrapping=TextWrapping.NoWrap;crumb.TextTrimming=TextTrimming.CharacterEllipsis;bar.Children.Add(crumb);
        var header=new Border{Background=Rail,Child=bar,BorderThickness=new Thickness(0,0,0,1),BorderBrush=Line};DockPanel.SetDock(header,Dock.Top);main.Children.Add(header);
        var footer=new DockPanel();var footerRow=new DockPanel{Margin=Pad(24,8)};
        var help=Btn(T("Справка · F1","Help · F1"),ShowPageHelp,false);
        help.Padding=Pad(8,2);help.MinHeight=24;help.Margin=new Thickness(8,0,0,0);
        DockPanel.SetDock(help,Dock.Right);footerRow.Children.Add(help);
        statusText=Txt(T("Локальная обработка данных","Local data processing"),12,Muted,false);footerRow.Children.Add(statusText);DockPanel.SetDock(footerRow,Dock.Bottom);footer.Children.Add(footerRow);
        progress=new ProgressBar{Height=3,IsIndeterminate=BrandDesign.Motion,Foreground=Accent,Visibility=Visibility.Hidden};progress.IsVisibleChanged+=delegate{UpdateStatus();};DockPanel.SetDock(progress,Dock.Top);footer.Children.Add(progress);
        var footerBorder=new Border{Background=Rail,Child=footer,BorderThickness=new Thickness(0,1,0,0),BorderBrush=Line};DockPanel.SetDock(footerBorder,Dock.Bottom);main.Children.Add(footerBorder);
        body=new StackPanel{Margin=new Thickness(BrandDesign.PagePadding,24,BrandDesign.PagePadding,30),MaxWidth=1200};scroll=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};main.Children.Add(scroll);
        UpdateNavigationWidth();Render();
    }
    private void UpdateStatus(){
        if(statusText==null||progress==null)return;
        bool running=(current=="home"&&homeAssessmentTask!=null&&!homeAssessmentTask.IsCompleted)||progress.Visibility==Visibility.Visible||reads.Values.Any(x=>!x.Done)||driverSearchRunning||vendorBusy||cleanupScan!=null||cleanupReleaseReviewPath!=null||
            (storageVolumeRead!=null&&!storageVolumeRead.IsCompleted)||(serviceRead!=null&&!serviceRead.IsCompleted)||(recoveryRead!=null&&!recoveryRead.IsCompleted)||
            (startupFolderRead!=null&&!startupFolderRead.IsCompleted)||(startupTaskRead!=null&&!startupTaskRead.IsCompleted)||
            (cleanupHistoryRead!=null&&!cleanupHistoryRead.IsCompleted)||(cleanupDestinationRead!=null&&!cleanupDestinationRead.IsCompleted)||(restorePointRead!=null&&!restorePointRead.IsCompleted)||
            (cleanupExclusionsRead!=null&&!cleanupExclusionsRead.IsCompleted)||(cleanupBatchRead!=null&&!cleanupBatchRead.IsCompleted)||(storageHealthRead!=null&&!storageHealthRead.IsCompleted)||
            fileSystemCheckCancellation!=null||maintenanceVerificationCancellation!=null||serviceRuntimeCancellation!=null||serviceEventCancellation!=null||serviceRecoveryReviewCancellation!=null||serviceTriggerCancellation!=null||serviceFailureCancellation!=null||storageEventCancellation!=null||storageTrimCancellation!=null||executableTrustCancellation!=null||busy;
        statusText.Text=running?T("Выполняется операция Windows…","Windows operation in progress…"):T("Локальная обработка данных","Local data processing");
        if(statusChip!=null){
            DateTime checkedAt;
            bool verified=dates.TryGetValue("home"+(en?"/en":"/ru"),out checkedAt);
            statusChip.Text=running?T("Выполняется проверка","Checking"):verified?T("Проверено ","Checked ")+checkedAt.ToString("HH:mm"):T("Ожидает проверки","Awaiting check");
        }
        progress.IsIndeterminate=progress.Visibility==Visibility.Visible&&BrandDesign.Motion&&IsActive;
        progress.Value=0; // Reduced motion and inactive windows keep a textual, non-numeric activity state.
    }
    private void UpdateNavigationWidth(){
        if(navigationWidth==null||nav==null||identityText==null||navToggle==null)return;
        bool next=compactRequested||(ActualWidth>0&&ActualWidth<940);
        bool changed=compact!=next||navPage=="";compact=next;
        navigationWidth.Width=new GridLength(compact?BrandDesign.RailCompactWidth:BrandDesign.RailWidth);
        identityText.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        bool narrow=ActualWidth>0&&ActualWidth<940;
        string label=narrow?T("Компактное меню для узкого окна","Compact menu for narrow window"):compact?T("Развернуть меню","Expand menu"):T("Свернуть меню","Collapse menu");
        navToggle.IsEnabled=!narrow;
        navToggle.ToolTip=label;AutomationProperties.SetName(navToggle,label);
        if(changed){navPage="";Navigation();}
    }
    private void Navigation(){
        if(navPage==current)return;navPage=current;nav.Children.Clear();var groups=new[]{T("Система","System"),T("Конфигурация","Configuration"),T("Инструменты","Tools")};
        for(int i=0;i<3;i++){
            if(compact){nav.Children.Add(new Border{Height=1,Background=Line,Margin=new Thickness(8,i==0?0:10,8,5)});}
            else {var label=Txt(groups[i].ToUpperInvariant(),10,Muted,true);label.Margin=new Thickness(10,i==0?0:10,0,5);nav.Children.Add(label);}
            foreach(var p in pages.Where(x=>x.Group==i)){
                bool active=current==p.Id;var b=Btn(Label(p),delegate{Go(p.Id);},false);
                b.HorizontalContentAlignment=compact?HorizontalAlignment.Center:HorizontalAlignment.Stretch;b.Padding=Pad(10,5);b.Margin=new Thickness(0,0,0,2);
                b.Background=active?Tint:Rail;b.BorderBrush=active?Tint:Rail;
                b.ToolTip=Label(p);
                var row=new StackPanel{Orientation=Orientation.Horizontal};row.Children.Add(Glyph(p.Glyph,active?Accent:Muted,17));
                if(!compact){var name=Txt(Label(p),13,active?Accent:Fg,active);name.Margin=new Thickness(12,0,0,0);row.Children.Add(name);}
                b.Content=row;nav.Children.Add(b);
            }
        }
    }
    private void Go(string id){bool changed=current!=id;current=id;if(search.Text.Length>0)search.Clear();else Render();scroll.ScrollToTop();if(changed)BrandDesign.Enter(body);}
    private string CacheKey(){return current+(en?"/en":"/ru");}
    private void Render(){
        revision++;body.Children.Clear();progress.Visibility=Visibility.Hidden;Navigation();UpdateStatus();
        var page=pages.First(p=>p.Id==current);crumb.Text=Label(page);
        if(!String.IsNullOrWhiteSpace(search.Text)){SearchResults(search.Text.Trim());return;}
        if(current=="settings"){Preferences();return;}
        if(RenderConfiguration(current))return;
        Heading(current=="home"?T("Состояние компьютера","Computer status"):Label(page),null);
        if(current=="drivers"){DriverPanel();AddReadStatus();return;}
        if(current=="home"){
            if(!welcomed)WelcomePanel();
            if(cache.ContainsKey(CacheKey()))ShowReport(cache[CacheKey()],dates[CacheKey()]);
            else LoadReport(revision,CacheKey(),current,en);
            return;
        }
        var actions=new WrapPanel();body.Children.Add(actions);
        actions.Children.Add(Btn(T("Обновить","Refresh"),delegate{cache.Remove(CacheKey());Render();},true));
        LoadActions(actions,current,revision);
        AddSettingsLink(actions); AddReadStatus();
        if(MaintenanceVerificationPage)RenderMaintenanceVerification();
        if(cache.ContainsKey(CacheKey()))ShowReport(cache[CacheKey()],dates[CacheKey()]);else LoadReport(revision,CacheKey(),current,en);
    }
    private async void LoadReport(int token,string key,string section,bool english){
        progress.Visibility=Visibility.Visible;
        var scan=new StackPanel();if(section=="home")scan.Children.Add(BrandDesign.Scanner(Accent,Line,Tint));
        var caption=Txt(T("Чтение данных Windows…","Reading Windows data…"),section=="home"?18:14,Fg,true);
        caption.HorizontalAlignment=HorizontalAlignment.Center;scan.Children.Add(caption);
        if(section=="home"){var description=Txt(T("Оборудование, драйверы, состояние Windows и накопители","Hardware, drivers, Windows status and storage"),13,Muted,false);description.HorizontalAlignment=HorizontalAlignment.Center;description.Margin=new Thickness(0,6,0,8);scan.Children.Add(description);}
        var activity=Surface(scan);body.Children.Add(activity);
        Task<string> work;
        if(!pending.TryGetValue(key,out work)){var cancel=new System.Threading.CancellationTokenSource();cancellation[key]=cancel;work=Task.Run(()=>SystemEngine.Read(section,english,cancel.Token));pending[key]=work;}
        var stop=Btn(T("Отменить сканирование","Cancel scan"),delegate{System.Threading.CancellationTokenSource c;if(cancellation.TryGetValue(key,out c))c.Cancel();},false);
        stop.HorizontalAlignment=HorizontalAlignment.Center;stop.Margin=new Thickness(0,10,0,0);scan.Children.Add(stop);
        try{cache[key]=await work;dates[key]=DateTime.Now;if(token==revision && !closed){Render();if(section=="home")BrandDesign.Enter(body);}}
        catch(Exception e){if(token==revision && !closed){progress.Visibility=Visibility.Hidden;body.Children.Remove(activity);string message=e is OperationCanceledException?T("Сканирование отменено.","Scan cancelled."):e.GetBaseException().Message;body.Children.Add(Txt(message,14,Muted,false));if(section=="home")body.Children.Add(HomeRetry());}}
        finally{if(pending.ContainsKey(key) && Object.ReferenceEquals(pending[key],work)){pending.Remove(key);cancellation[key].Dispose();cancellation.Remove(key);}}
    }
    private void ShowReport(string report,DateTime stamp){
        if(current!="home"){
            var date=Txt(T("Последняя проверка","Last checked")+"   "+stamp.ToString("HH:mm:ss"),12,Muted,false);date.Margin=new Thickness(1,5,0,12);body.Children.Add(date);
        }
        ReportCards(report);
    }
    private void ConfirmAction(SystemAction action){
        if((maintenanceVerificationCancellation!=null||!SystemFileVerification.CanStart)&&MaintenanceVerificationAction(action.Id))return;
        string detail=action.Detail+(action.Elevated?Environment.NewLine+T("Windows запросит права администратора.","Windows will request administrator approval."):"");
        if(!Confirm(action.Title,detail))return;if(action.Id.StartsWith("stage.",StringComparison.Ordinal))ResetDriverPanel();bool english=en;if(action.Id=="scan-drivers" || action.Id=="scan-updates" || action.Id=="trim-status"){RunRead(action.Id,action.Title,()=>SystemEngine.Run(action.Id,english));return;}RunAction(action.Title,()=>SystemEngine.Run(action.Id,english));
    }
    private bool Confirm(string title,string detail){return MessageBox.Show(this,detail,title,MessageBoxButton.OKCancel,MessageBoxImage.Information,MessageBoxResult.Cancel)==MessageBoxResult.OK;}
    private async void RunAction(string title,Func<string> operation){
        busy=true;IsEnabled=false;progress.Visibility=Visibility.Visible;string result;
        try{result=await Task.Run(operation);}catch(Exception e){result=e.GetBaseException().Message;}
        finally{IsEnabled=true;busy=false;progress.Visibility=Visibility.Hidden;}
        cache.Clear();ResetHomeAssessment();Render();ReportDialog(title,result);
    }
    private void ReportDialog(string title,string report){
        var dialog=new Window{Owner=this,Title=title,Width=Math.Min(740,Width-54),Height=Math.Min(560,Height-48),WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=Bg,Foreground=Fg,FontFamily=FontFamily,Content=new TextBox{Text=report,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Background=Card,Foreground=Fg,BorderThickness=new Thickness(0),Padding=new Thickness(18)}};
        dialog.PreviewKeyDown+=delegate(object sender,KeyEventArgs args){if(args.Key==Key.Escape){args.Handled=true;dialog.Close();}};
        AutomationProperties.SetName(dialog,title);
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
    private void WelcomePanel(){
        var panel=new StackPanel();panel.Children.Add(Txt(T("Начало работы","Welcome"),21,Fg,true));
        var copy=Txt(T("Выберите язык и основной сценарий. Для просмотра права администратора не нужны. При изменении системы Windows может запросить разрешение. Если отказаться, просмотр останется доступен.",
            "Choose your language and primary use. Browsing needs no administrator rights. Windows may request permission for system changes. If you decline, you can still browse."),13,Muted,false);
        copy.Margin=new Thickness(0,6,0,12);panel.Children.Add(copy);
        var languages=new WrapPanel();languages.Children.Add(Btn("Русский",()=>SavePrefs(false,light),!en));languages.Children.Add(Btn("English",()=>SavePrefs(true,light),en));panel.Children.Add(languages);
        var scenarios=new WrapPanel();var selectors=new Dictionary<string,Button>();
        foreach(string item in new[]{"Gaming","Work","Developer","Balanced"}){
            string scenario=item;var option=Btn(PresetLabel(scenario),delegate{
                welcomeScenario=scenario;
                foreach(var choice in selectors){bool active=choice.Key==scenario;choice.Value.Background=active?Tint:Card;choice.Value.Foreground=active?Accent:Fg;choice.Value.BorderBrush=active?Accent:Line;}
            },welcomeScenario==scenario);selectors.Add(scenario,option);scenarios.Children.Add(option);
        }
        languages.Children.Add(scenarios);
        var finish=Btn(T("Сохранить выбор","Save selection"),delegate{
            using(var key=Registry.CurrentUser.CreateSubKey(PrefKey)){key.SetValue("WelcomeCompleted",1);key.SetValue("PreferredScenario",welcomeScenario);}
            welcomed=true;chosen.Clear();chosen.UnionWith(ProfileEngine.Preset(welcomeScenario));preset=welcomeScenario;Render();
        },true);finish.HorizontalAlignment=HorizontalAlignment.Left;languages.Children.Add(finish);body.Children.Add(Surface(panel));
    }
    private void ShowPageHelp(){
        var page=pages.FirstOrDefault(p=>p.Id==current);
        if(page==null)return;
        ReportDialog(T("Справка — ","Help — ")+Label(page),PageHelp(current,en)+Environment.NewLine+Environment.NewLine+
            T("Ctrl+K открывает поиск. Esc закрывает справку. Для просмотра не нужны права администратора. Откажитесь от запроса Windows, если не планировали изменение.",
              "Ctrl+K opens search. Esc closes help. Browsing requires no elevation. Decline any unexpected Windows permission prompt."));
    }

    private static string PageHelp(string section,bool english){
        switch(section){
            case "home":return english?"Wait for the local checks. Scan again if a source is unavailable. Online driver search starts separately.":"Дождитесь окончания локальной проверки. Если данные недоступны, повторите проверку. Поиск драйверов в интернете запускается отдельно.";
            case "drivers":return english?"Select Search and compare versions and sources. Only one VirtIO Net version pair is tested for installation. Staging changes the Driver Store. Restoring a binding leaves the package there.":"Нажмите «Поиск». Сравните версию и источник. Новая версия ещё не означает допуск к установке. В этой сборке проверена только одна пара версий VirtIO Net. Подготовка пакета меняет хранилище драйверов. Откат привязки не удаляет пакет.";
            case "diagnostics":return english?"Refresh the inventory and compare it with Device Manager. A blank field means Windows returned no value. System file checks may take several minutes.":"Обновите сведения и сравните данные с диспетчером устройств. Пустое поле означает, что источник Windows не вернул значение. Проверка системных файлов может занять несколько минут.";
            case "storage":return english?"Choose a volume and review the files. Check free space for the backup before cleanup. Keep the archive drive connected until the operation finishes.":"Выберите том и просмотрите список файлов. Перед очисткой проверьте место для копии. Не отключайте накопитель с архивом до завершения операции.";
            case "network":return english?"Find the active adapter. Compare its address, gateway and DNS with your network settings. Hide addresses before sharing screenshots.":"Убедитесь, что нужный адаптер активен. Сравните его адрес, шлюз и DNS с параметрами сети. Скройте адреса перед публикацией снимка.";
            case "security":return english?"Unavailable means protection could not be verified. Check antivirus and firewall in Windows Security. Contact your administrator on managed devices.":"Статус «Недоступно» не подтверждает наличие защиты. Проверьте антивирус и брандмауэр в разделе «Безопасность Windows». На управляемом устройстве обратитесь к администратору.";
            case "apps":return english?"Check the app and version. Save data before removal. Removal affects the current account. A Store reinstall does not restore local data.":"Проверьте название и версию. Сохраните данные до удаления. Действие относится к текущей учётной записи. Повторная установка через Store не возвращает локальные данные.";
            case "software":return english?"Check WinGet first. Select programs and review the queue. Stopping the queue does not undo the running installer. Check history for results.":"Сначала проверьте WinGet. Выберите программы и просмотрите очередь. Остановка очереди не отменяет уже запущенный установщик. Результаты смотрите в истории.";
            case "startup":return english?"Review startup entries from each source. Check the purpose of an entry before disabling it. Compare the result after the next sign-in.":"Проверка запуска собирает записи из нескольких источников. Уточните назначение каждой записи перед отключением. Сравните результат после следующего входа.";
            case "services":return english?"Review dependencies and current status. Startup type controls future behavior. Changing it alone does not stop a running service.":"Проверьте зависимости и текущее состояние. Тип запуска определяет поведение в будущем. Изменение типа запуска само по себе не останавливает службу.";
            case "privacy":return english?"Compare the current and proposed values. Check which account is affected. Organization policies may restrict changes.":"Сравните текущее и предлагаемое значение. Проверьте, для какой учётной записи действует настройка. Политика организации может ограничить изменение.";
            case "repair":return english?"Start with verification only. Save open files before repairs. Wait for the Windows report, then repeat diagnostics.":"Начните с проверки без исправлений. Сохраните открытые файлы перед восстановлением. Дождитесь отчёта Windows, затем повторите диагностику.";
            case "settings":return english?"Change the theme, language and update schedule here. Unsigned releases require manual installation. Retry later after a network error.":"Здесь меняются тема, язык и частота проверки версий. Для неподписанных выпусков доступно только ручное обновление. При сетевой ошибке повторите проверку позже.";
            case "optimization":return english?"Choose a scenario and review checked settings. Keep only the changes you need. Compare results with the previous state in history.":"Выберите сценарий и проверьте отмеченные параметры. Оставьте только нужные изменения. Сравните результат с исходным состоянием в журнале.";
            case "profiles":return english?"Choose settings and save a profile. Review imported selections before applying them. Availability depends on Windows edition and policies.":"Выберите параметры и сохраните профиль. Импортированный набор проверьте перед применением. Доступность параметров зависит от редакции и политики Windows.";
            case "tweaks":return english?"Select a setting and review all selections, including filtered items. Disabling the five-Shift shortcut preserves other Sticky Keys settings.":"Отметьте настройку и просмотрите весь выбор, включая скрытые фильтром пункты. Отключение вызова пятью нажатиями Shift сохраняет остальные параметры залипания.";
            case "recovery":return english?"Open the relevant journal. Compare current and saved values. Investigate changes made outside Winluma before proceeding. Only supported actions can be restored.":"Откройте журнал нужной операции. Сверьте текущее и сохранённое значения. Если состояние изменилось вне Winluma, сначала уточните причину. Откат доступен только для поддерживаемых операций.";
            default:throw new ArgumentException("Unknown section.");
        }
    }

    private void Preferences(){
        Heading(T("Параметры приложения","Preferences"),null);
        var stack=new StackPanel();stack.Children.Add(Txt(T("Оформление","Appearance"),16,Fg,true));
        var row=new WrapPanel{Margin=new Thickness(0,10,0,0)};stack.Children.Add(row);
        row.Children.Add(Btn(T("Тёмная","Dark"),delegate{SavePrefs(en,false);},!light));row.Children.Add(Btn(T("Светлая","Light"),delegate{SavePrefs(en,true);},light));body.Children.Add(Surface(stack));
        stack=new StackPanel();stack.Children.Add(Txt(T("Язык интерфейса","Display language"),16,Fg,true));row=new WrapPanel{Margin=new Thickness(0,10,0,0)};stack.Children.Add(row);
        row.Children.Add(Btn("Русский",delegate{SavePrefs(false,light);},!en));row.Children.Add(Btn("English",delegate{SavePrefs(true,light);},en));body.Children.Add(Surface(stack));
        body.Children.Add(Txt(T("Установленная версия ","Installed version ")+ReleaseEngine.Version,15,Fg,true));
        UpdatePreferences();
        AddReadStatus();
    }
    private void SavePrefs(bool english,bool pale){
        using(var k=Registry.CurrentUser.CreateSubKey(PrefKey)){k.SetValue("Language",english?"en":"ru");k.SetValue("Theme",pale?"light":"dark");}
        en=english;light=pale;Build();
    }
}
}
