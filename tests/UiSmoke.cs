using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Wsm.Tests
{
    public static class UiSmoke
    {
        private static Shell window;
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        private static T Field<T>(string name)
        {
            return (T)typeof(Shell).GetField(name, Private).GetValue(window);
        }

        private static void Call(string method, params object[] args)
        {
            typeof(Shell).GetMethod(method, Private).Invoke(window, args);
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void CaptureHostedView(string environmentVariable,string description)
        {
            string requested=Environment.GetEnvironmentVariable(environmentVariable);
            if(String.IsNullOrEmpty(requested))return;
            if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")
                throw new InvalidOperationException("UI capture requires a disposable hosted runner.");
            string folder=Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP")).TrimEnd('\\')+"\\";
            string path=Path.GetFullPath(requested);
            if(!path.StartsWith(folder,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("UI capture must stay in the runner temp directory.");
            window.UpdateLayout();Pump();var visual=(FrameworkElement)window.Content;
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth),(int)Math.Ceiling(visual.ActualHeight),96,96,PixelFormats.Pbgra32);
            bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var stream=File.Create(path))encoder.Save(stream);
            Console.WriteLine("PASS: actual hosted "+description+" captured.");
        }

        private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            foreach (object item in LogicalTreeHelper.GetChildren(root))
            {
                var node = item as DependencyObject;
                if (node == null) continue;
                if (node is T) yield return (T)node;
                foreach (var child in Descendants<T>(node)) yield return child;
            }
        }

        private static void NavigationSmoke()
        {
            var design=typeof(Shell).Assembly.GetType("Wsm.BrandDesign",true);
            var enter=design.GetMethod("Enter",BindingFlags.Static|BindingFlags.NonPublic);
            var target=new Border();
            enter.Invoke(null,new object[]{target});
            bool animated=SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
            Assert(target.HasAnimatedProperties==animated,"Transition ignored the user's animation settings.");
            var transition=Stopwatch.StartNew();
            while(transition.ElapsedMilliseconds<400) { Pump(); Thread.Sleep(10); }
            Assert(target.Opacity==1.0,"Page transition left the content dimmed.");
            Console.WriteLine("PASS page transition, system motion preference and final opacity.");
            window.Width=1240;Pump();window.UpdateLayout();
            Assert(!Field<bool>("compact"),"Expanded navigation missing.");
            var toggle=Field<Button>("navToggle");toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(Field<bool>("compact")&&Field<ColumnDefinition>("navigationWidth").Width.Value==68,"Manual compact navigation failed.");
            var destinations=Field<StackPanel>("nav").Children.OfType<Button>().ToArray();
            Assert(destinations.Length==17&&destinations.All(b=>!String.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(b))),
                "Compact navigation destinations or accessible labels missing.");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(!Field<bool>("compact"),"Manual expanded navigation failed.");
            window.Width=850;Pump();
            Assert(Field<bool>("compact")&&!toggle.IsEnabled,"Responsive compact navigation failed.");
            window.Width=1240;Pump();
            Assert(!Field<bool>("compact")&&toggle.IsEnabled,"Responsive expanded navigation failed.");
            Console.WriteLine("PASS: compact/expanded navigation, narrow window adaptation and accessible navigation labels.");
        }

        private static void DriverSelection(bool english)
        {
            var candidates = new[] {
                new DriverCandidate { Instance="TEST-A", Name="Test device A", CurrentInf="oem1.inf", Inf="oem2.inf", Version="1.2", Provider="Fixture" },
                new DriverCandidate { Instance="TEST-B", Name="Test device B", CurrentInf="oem3.inf", Inf="oem4.inf", Version="2.0", Provider="Fixture" }
            };
            typeof(Shell).GetField("driverCandidates", Private).SetValue(window, candidates);
            Field<HashSet<string>>("batchSelection").Clear();
            Call("Go", "drivers");
            var panel = Field<StackPanel>("body");
            var list = Descendants<ComboBox>(panel).Single();
            Assert(list.Items.Count == 2, "Missing local package choices.");
            var checks=Descendants<CheckBox>(panel).Where(c=>c.Tag is DriverCandidate).ToArray();
            Assert(checks.Length==2, "Missing batch checkboxes.");
            var apply=Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Back up and install selected drivers":"Сохранить копии и установить драйверы"));
            Assert(!apply.IsEnabled,"Update action enabled for empty selection.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Selected ":"Выбрано ")+"0 / 20"),"Missing initial selected count.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(english?"original drivers backed up":"резервную копию исходных драйверов")),"Missing backup guarantee in the update panel.");
            checks[0].IsChecked=true;checks[1].IsChecked=true;
            Assert(Field<HashSet<string>>("batchSelection").Count==2&&Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Selected ":"Выбрано ")+"2 / 20"),"Live selected count did not track checked packages.");
            Assert(!apply.IsEnabled&&Descendants<TextBlock>(panel).Any(x=>x.Text.StartsWith(english?"Comparison only":"Только для сравнения")),"An unverified selection must explain why installation is disabled.");
            checks[0].IsChecked=false;checks[1].IsChecked=false;
            Assert(!apply.IsEnabled&&Field<HashSet<string>>("batchSelection").Count==0,"Clearing selection did not disable the batch action.");
            list.SelectedIndex = 1;
            Assert(Descendants<TextBlock>(panel).Any(t => t.Text.Contains("TEST-B") && t.Text.Contains("oem3.inf → oem4.inf")), "Selected device or INF is wrong.");
            Assert(Descendants<Button>(panel).Any(b => Equals(b.Content,english ? "Install selected package" : "Установить выбранный пакет")), "Missing installation preview entry point.");
        }
        private static void DriverCommandIdentities()
        {
            var validate = typeof(Shell).Assembly.GetType("Wsm.DriverCenter")
                .GetMethod("ValidCommand",BindingFlags.Static | BindingFlags.NonPublic);
            string hex = new String('a',64);
            string guid = "10b226b5-234d-4e93-a222-40cf92d3f873";
            Func<string,string,bool> valid = (op,id) => (bool)validate.Invoke(null,new object[]{op,id});
            Assert(valid("install",hex) && valid("stage-vendor",hex) && valid("rollback",guid.Replace("-","")) && valid("stage",guid+".2") && valid("batch-backup",hex+","+new String('b',64))&&valid("batch-update",hex),"Valid driver identity rejected.");
            Assert(!valid("stage-vendor",hex+" ") && !valid("stage-vendor",@"C:\driver.exe") && !valid("install",hex+" ") && !valid("rollback"," "+guid.Replace("-","")) &&
                !valid("stage",guid+".02") && !valid("stage",guid+".2 /extra") &&
                !valid("install",@"C:\driver.inf") && !valid("batch-backup",hex+","+hex) && !valid("batch-backup",hex+", C:\\driver.inf") && !valid("batch-update",@"C:\driver.inf")&&!valid("batch-update",hex+","+hex)&&!valid("unknown",hex),"Unexpected driver identity accepted.");
        }

        private static void VendorSelection(bool english)
        {
            var device=new VendorDevice{Instance="GPU-A",Name="Fixture GPU A",Vendor="NVIDIA",Class="Display"};
            var second=new VendorDevice{Instance="GPU-B",Name="Fixture GPU B",Vendor="AMD",Class="Display"};
            string hash=new String('a',64),root=Path.Combine(Path.GetTempPath(),"WSM-ui-fixture");
            var inf=(VendorInfCandidate)Activator.CreateInstance(typeof(VendorInfCandidate),Private,null,
                new object[]{root,Path.Combine(root,"fixture.inf"),"NVIDIA","1.2","PCI\\VEN_10DE&DEV_1234",hash},null);
            var inspect=(VendorInspection)Activator.CreateInstance(typeof(VendorInspection),Private,null,new object[]{"Verified fixture"},null);
            typeof(VendorInspection).GetProperty("Candidates").SetValue(inspect,new[]{inf},null);
            typeof(VendorInspection).GetField("Device",Private).SetValue(inspect,device);
            typeof(Shell).GetField("vendorDevices",Private).SetValue(window,new[]{device,second});
            typeof(Shell).GetField("vendorInstance",Private).SetValue(window,device.Instance);
            typeof(Shell).GetField("vendorInspection",Private).SetValue(window,inspect);
            Call("Go","drivers");
            var panel=Field<StackPanel>("body");
            string stage=english?"Stage INF in Driver Store":"Добавить INF в Driver Store";
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,stage)),"Missing verified vendor INF staging control.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text.Contains("fixture.inf")&&t.Text.Contains(hash)),"Missing verified INF details.");
            var vendorList=Descendants<ComboBox>(panel).First(c=>c.Items.OfType<ComboBoxItem>().Any(x=>x.Tag is VendorDevice));
            vendorList.SelectedIndex=1;Pump();
            Assert(Field<VendorInspection>("vendorInspection")==null,"Vendor preview leaked across device change.");
            Assert(!Descendants<Button>(Field<StackPanel>("body")).Any(b=>Equals(b.Content,stage)),"Stale vendor staging control after device change.");
            typeof(Shell).GetField("vendorDevices",Private).SetValue(window,null);
            typeof(Shell).GetField("vendorInstance",Private).SetValue(window,null);

            var selected=new DriverCandidate{Instance="GPU-A",Name="Selected fixture",CurrentInf="oem1.inf",Inf="oem2.inf",Hash=hash};
            var other=new DriverCandidate{Instance="GPU-B",Name="Other fixture",CurrentInf="oem3.inf",Inf="oem4.inf",Hash=new String('b',64)};
            var alternate=new DriverCandidate{Instance="GPU-A",Name="Wrong INF alternative",CurrentInf="oem1.inf",Inf="oem5.inf",Hash=new String('c',64)};
            var refreshed=new[]{alternate,other,selected};
            var key=typeof(Shell).Assembly.GetType("Wsm.DriverTicket").GetMethod("Key",BindingFlags.Public|BindingFlags.Static);
            Func<DriverCandidate,string> ticket=c=>(string)key.Invoke(null,new object[]{c});
            var batch=Field<HashSet<string>>("batchSelection");batch.Clear();
            batch.Add(ticket(other));batch.Add(ticket(alternate));
            var external=Field<HashSet<UnifiedDriverOffer>>("externalBatchSelection");external.Clear();
            var conflictingExternal=new UnifiedDriverOffer{Instance=selected.Instance};var unrelatedExternal=new UnifiedDriverOffer{Instance="TEST-NET"};
            external.Add(conflictingExternal);external.Add(unrelatedExternal);
            var selectMatch=typeof(Shell).GetMethod("SelectPreparedMatch",Private);
            Assert((bool)selectMatch.Invoke(window,new object[]{refreshed,selected.Instance,hash}),"Could not select prepared driver's digest.");
            Assert(batch.Count==2&&batch.Contains(ticket(selected))&&batch.Contains(ticket(other)),"Prepared driver batch selection lost another device or retained a conflicting INF.");
            Assert(external.SetEquals(new[]{unrelatedExternal}),"Manual staging retained a remote selection for the same device or lost another selection.");
            Assert(!(bool)selectMatch.Invoke(window,new object[]{refreshed,selected.Instance,new String('f',64)}),"Unknown INF digest selected for batch.");
            batch.Clear();external.Clear();
        }
        private static void UnifiedDriverSelection(bool english)
        {
            using(var cancel=new System.Threading.CancellationTokenSource()){
                cancel.Cancel();
                bool cancelled=false;
                var scanner=typeof(Shell).Assembly.GetType("Wsm.UnifiedDriverScan",true);
                var scan=scanner.GetMethods(System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)
                    .Single(m=>m.Name=="Scan"&&m.GetParameters().Length==3);
                try{scan.Invoke(null,new object[]{english,cancel.Token,null});}
                catch(System.Reflection.TargetInvocationException ex){cancelled=ex.InnerException is OperationCanceledException;}
                Assert(cancelled,"Cancelled search attempted a new inventory.");
            }
            var older=new DriverCandidate{Instance="TEST-UPDATE",Name="Confirmed fixture",CurrentInf="oem4.inf",Inf="oem5.inf",CurrentProvider="Fixture",Provider="Fixture",CurrentVersion="1.0",Version="2.0",Rank=0x100};
            var newest=new DriverCandidate{Instance="TEST-UPDATE",Name="Confirmed fixture",CurrentInf="oem4.inf",Inf="oem6.inf",CurrentProvider="Fixture",Provider="Fixture",CurrentVersion="1.0",Version="3.0",Rank=0x200};
            var differentProvider=new DriverCandidate{Instance="TEST-ALTERNATE",Name="Alternative fixture",CurrentInf="oem7.inf",Inf="oem8.inf",CurrentProvider="Microsoft",Provider="Fixture",CurrentVersion="1.0",Version="99.0"};
            var vendor=new VendorDevice{Instance="TEST-VENDOR",Name="Vendor fixture",Vendor="Intel",Class="Net",Page="https://www.intel.com/",Download="https://downloadmirror.intel.com/driver.zip"};
            var portal=new VendorDevice{Instance="TEST-PORTAL",Name="Portal fixture",Vendor="Realtek",Class="Net",Page="https://www.realtek.com/download"};
            var wua=new UnifiedDriverOffer{Title="WU compatible",Source="Windows Update",Status="wua",Device="WU fixture",Instance="TEST-WUA",WuaKey="10b226b5-234d-4e93-a222-40cf92d3f873.2",CurrentInf="oem9.inf",CurrentVersion="1.2",BatchEligible=true,OriginalKey=new string('a',64)};
            var competingWua=new UnifiedDriverOffer{Title="WU for local device",Source="Windows Update",Status="wua",Device=older.Name,Instance=older.Instance,WuaKey="531817b5-234d-4e93-a222-40cf92d3f873.4",CurrentInf=older.CurrentInf,CurrentVersion=older.CurrentVersion,BatchEligible=true,OriginalKey=new string('b',64)};
            var directVendor=new UnifiedDriverOffer{Title="Source offer",Source="Intel",Status="vendor",Device=vendor.Name,Instance=vendor.Instance,Vendor=vendor,CurrentInf="oem10.inf",CurrentVersion="1.2",BatchEligible=true,OriginalKey=new string('c',64)};
            var unavailableWua=new UnifiedDriverOffer{Title="No verified original",Source="Windows Update",Status="wua",Device="No rollback fixture",Instance="TEST-WUA-UNAVAILABLE",WuaKey="289217b5-234d-4e93-a222-40cf92d3f873.3",BatchEligible=true};
            var fixture=new UnifiedDriverResult{
                DeviceCount=12,Local=new[]{older,newest,differentProvider},Vendors=new[]{vendor,portal},
                Errors=new[]{"Offline fixture"},
                Offers=new[]{
                    new UnifiedDriverOffer{Title="Active candidate",Source="Driver Store",Status="update",Device=older.Name,Instance=older.Instance,Candidate=older},
                    wua,competingWua,directVendor,unavailableWua,
                    new UnifiedDriverOffer{Title="Portal offer",Source="Realtek",Status="portal",Device=portal.Name,Instance=portal.Instance,Vendor=portal},
                    new UnifiedDriverOffer{Title="Missing fixture",Detail="PnP 28",Source="Windows",Status="missing",Device="Unknown device",Instance="TEST-MISSING"}
                }
            };
            typeof(Shell).GetField("driverSearchResult",Private).SetValue(window,fixture);
            typeof(Shell).GetField("driverCandidates",Private).SetValue(window,fixture.Local);
            typeof(Shell).GetField("vendorDevices",Private).SetValue(window,fixture.Vendors);
            Field<HashSet<string>>("batchSelection").Clear();
            var external=Field<HashSet<UnifiedDriverOffer>>("externalBatchSelection");external.Clear();
            Call("Go","drivers");Pump();
            var panel=Field<StackPanel>("body");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Search offline":"Поиск без интернета")),"Offline search is missing.");
            string search=english?"Search":"Поиск";
            Assert(Descendants<Button>(panel).Count(b=>Equals(b.Content,search))==1,"Missing or duplicate unified search.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text.Contains("Offline fixture")),"Missing partial-source error.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text.Contains("PnP 28")),"Missing unknown-device result.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text.Contains("1.2")&&t.Text.Contains("oem9.inf")),"Missing current driver version and INF.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(english?"Website verification required":"Требуется подтверждение на сайте")),"Portal status is not distinct.");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Stage package":"Подготовить пакет")),"Missing WUA preparation action.");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Device Manager":"Диспетчер устройств")),"Missing driver recovery route.");
            var externalChecks=Descendants<CheckBox>(panel).Where(c=>c.Tag is UnifiedDriverOffer).ToArray();
            Assert(externalChecks.Length==3&&externalChecks.Any(c=>ReferenceEquals(c.Tag,directVendor))&&!externalChecks.Any(c=>ReferenceEquals(c.Tag,unavailableWua)),"Batch must expose WUA and direct vendor offers, excluding unavailable or portal-only packages.");
            var selectAvailable=Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Select offers for comparison":"Отметить предложения для сравнения"));
            selectAvailable.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            panel=Field<StackPanel>("body");
            Assert(external.SetEquals(new[]{wua,competingWua,directVendor})&&Field<HashSet<string>>("batchSelection").Count==0,"Combined selection ignored source priority or omitted eligible external packages.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Selected ":"Выбрано ")+"3 / 20"),"Mixed batch count missing.");
            var select=Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Select newer versions for comparison":"Отметить новые версии для сравнения"));
            select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            var batch=Field<HashSet<string>>("batchSelection");
            var key=typeof(Shell).Assembly.GetType("Wsm.DriverTicket").GetMethod("Key",BindingFlags.Public|BindingFlags.Static);
            string expected=(string)key.Invoke(null,new object[]{newest});
            Assert(batch.Count==1&&batch.Contains(expected)&&external.Count==0,"The selector included an unconfirmed provider or duplicate device instead of the newest exact package.");
            panel=Field<StackPanel>("body");
            var checks=Descendants<CheckBox>(panel).Where(c=>c.Tag is DriverCandidate).ToArray();
            externalChecks=Descendants<CheckBox>(panel).Where(c=>c.Tag is UnifiedDriverOffer).ToArray();
            Assert(checks.Count(c=>c.IsChecked==true)==1,"Comparison selection did not appear.");
            Assert(!Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Install selected package":"Установить выбранный пакет")).IsEnabled&&
                !Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Back up and install selected drivers":"Сохранить копии и установить драйверы")).IsEnabled&&
                Descendants<TextBlock>(panel).Any(x=>x.Text.StartsWith(english?"Comparison only":"Только для сравнения")),
                "An untested local update must remain review-only for both installation paths.");
            externalChecks.Single(c=>ReferenceEquals(c.Tag,competingWua)).IsChecked=true;
            Assert(checks.Count(c=>c.IsChecked==true)==0&&batch.Count==0&&external.Contains(competingWua),"Selecting an external offer did not uncheck the conflicting local update.");
            checks.Single(c=>ReferenceEquals(c.Tag,older)).IsChecked=true;
            Assert(checks.Count(c=>c.IsChecked==true)==1&&batch.Contains((string)key.Invoke(null,new object[]{older}))&&external.Count==0,"Choosing another INF for the same device left conflicting selections.");
            externalChecks.Single(c=>ReferenceEquals(c.Tag,wua)).IsChecked=true;
            Assert(batch.Count==1&&external.Count==1&&Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Selected ":"Выбрано ")+"2 / 20"),"Mixed local and remote selection not reflected in shared count.");
            // A local-only refresh temporarily has no candidate list. Both selections must
            // survive until the refreshed inventory is available, without enabling updating.
            typeof(Shell).GetField("driverCandidates",Private).SetValue(window,null);
            typeof(Shell).GetField("loadingCandidates",Private).SetValue(window,true);
            Call("Go","drivers");panel=Field<StackPanel>("body");
            Assert(batch.Count==1&&external.Count==1,"Local inventory refresh discarded a checked local or remote update.");
            Assert(!Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Back up and install selected drivers":"Сохранить копии и установить драйверы")).IsEnabled,"Update action enabled during local refresh.");
            typeof(Shell).GetField("driverCandidates",Private).SetValue(window,fixture.Local);
            typeof(Shell).GetField("loadingCandidates",Private).SetValue(window,false);
            Call("Go","drivers");panel=Field<StackPanel>("body");
            Assert(Descendants<CheckBox>(panel).Count(c=>c.IsChecked==true)==2,"Selections were not restored after local inventory refresh.");
            var batchId=Guid.NewGuid();
            var undoId=Guid.NewGuid();
            typeof(Shell).GetField("rollbackOptions",Private).SetValue(window,new[]{
                new DriverJournalRecord{Selection=newest,BackupId=batchId,Status="PendingRestart",ActiveInf=newest.CurrentInf},
                new DriverJournalRecord{Id=undoId,Selection=differentProvider,BackupId=batchId,Status="Installed",ActiveInf=differentProvider.Inf,RollbackAvailable=true}
            });
            Call("Go","drivers");
            panel=Field<StackPanel>("body");
            Assert(Descendants<TextBlock>(panel).Count(t=>t.Text.Contains(batchId.ToString("N")))==2,"Batch backup location missing from the driver history.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(english?"Verification is pending":"Проверка ожидает")),"Pending restart state is missing from the driver history.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Active INF ":"Активный INF ")+differentProvider.Inf),"Missing verified active INF in driver history.");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Verify active INFs":"Проверить активные INF")),"History refresh missing.");
            Assert(Descendants<Button>(panel).Any(b=>(System.Windows.Automation.AutomationProperties.GetName(b)??"").EndsWith(differentProvider.Instance)),"Rollback lacks device identity.");
            Assert(Descendants<Button>(panel).Count(b=>System.Windows.Automation.AutomationProperties.GetAutomationId(b)=="DriverRollback."+undoId.ToString("N"))==1,"Rollback must reference its transaction.");
            Assert(Descendants<Button>(panel).Count(b=>Equals(b.Content,english?"Roll back driver":"Откатить драйвер"))==1,"Rollback offered to a pending restart or missing for a verified driver.");
            typeof(Shell).GetField("driverCandidates",Private).SetValue(window,new DriverCandidate[0]);
            Call("Go","drivers");panel=Field<StackPanel>("body");
            Assert(Descendants<CheckBox>(panel).Count(c=>c.Tag is UnifiedDriverOffer)==3&&Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Back up and install selected drivers":"Сохранить копии и установить драйверы")),"External-only update queue missing when no local alternatives are staged.");
            fixture.Offers=fixture.Offers.Concat(Enumerable.Range(0,22).Select(i=>new UnifiedDriverOffer{
                Title="Extra fixture "+i,Device="Extra",Instance="TEST-EXTRA-"+i,CurrentInf="oem42.inf",CurrentVersion="1.0",Source="Windows Update",Status="wua",
                WuaKey=Guid.NewGuid().ToString("D")+".1",BatchEligible=true,OriginalKey=new string('d',64)
            })).ToArray();
            Call("Go","drivers");panel=Field<StackPanel>("body");
            Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Select offers for comparison":"Отметить предложения для сравнения"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();panel=Field<StackPanel>("body");
            Assert(external.Count==20&&Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Selected ":"Выбрано ")+"20 / 20"),"Combined selection exceeded the queue limit.");
            var excess=Descendants<CheckBox>(panel).First(c=>c.Tag is UnifiedDriverOffer&&c.IsChecked==false);
            Assert(!excess.IsEnabled,"An unrelated extra package remained available when the queue was full.");
            excess.IsChecked=true;Assert(excess.IsChecked==false&&external.Count==20,"Programmatic extra package bypassed the queue limit.");
            Call("ResetDriverPanel");
            Assert(external.Count==0&&batch.Count==0,"Combined selection survived a driver scan reset.");
            typeof(Shell).GetField("vendorDevices",Private).SetValue(window,null);
            typeof(Shell).GetField("vendorInstance",Private).SetValue(window,null);
            typeof(Shell).GetField("vendorOffer",Private).SetValue(window,null);
        }

        private static void OptimizationSelection(bool english)
        {
            Call("Go","profiles");Pump();var panel=Field<StackPanel>("body");
            if(new Version(ReleaseEngine.Version.Split('-')[0])>=new Version(1,2,0)) {
                var profileName=Descendants<TextBox>(panel).Single(box=>System.Windows.Automation.AutomationProperties.GetName(box)==(english?"Profile name":"Название профиля"));
                Assert(profileName.MinWidth>=220,"Profile name field is too narrow.");
                profileName.Text="New profile draft";
                Call("Go","profiles");Pump();panel=Field<StackPanel>("body");
                Assert(Descendants<TextBox>(panel).Any(box=>box.Text=="New profile draft"),"Profile draft lost on redraw.");
            }
            Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Open profile":"Открыть профиль"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(Field<HashSet<string>>("chosen").SetEquals(new[]{"extensions","hidden"}),"Saved profile did not restore its checked settings.");
            Call("Go","optimization");panel=Field<StackPanel>("body");
            Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Gaming":"Игры")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            panel=Field<StackPanel>("body");
            Assert(Field<HashSet<string>>("chosen").SetEquals(ProfileEngine.Preset("Gaming")),"Gaming preset selection is incomplete.");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Gaming and display diagnostics":"Диагностика игр и дисплеев")),"Gaming diagnostics action missing.");
            Assert(Descendants<CheckBox>(panel).Any(c=>Equals(c.Tag,"game-mode")),"Game Mode setting missing.");
            var power=Descendants<CheckBox>(panel).Where(c=>c.Tag is string&&((string)c.Tag).StartsWith("power-")).ToArray();
            Assert(power.Length==3,"Three power plan choices missing.");
            var available=power.Where(c=>c.IsEnabled).ToArray();
            if(available.Length>=2){available[0].IsChecked=true;available[1].IsChecked=true;Assert(power.Count(c=>c.IsChecked==true)==1,"Power plan choices conflict.");}
            var previous=new HashSet<string>(Field<HashSet<string>>("chosen"));
            Call("Go","tweaks");panel=Field<StackPanel>("body");
            var filter=Descendants<TextBox>(panel).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==(english?"Filter settings":"Поиск настроек"));
            filter.Text="game-mode";
            Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Filter":"Найти")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            var filtered=Descendants<CheckBox>(Field<StackPanel>("body")).Where(c=>c.Tag is string).ToArray();
            Assert(filtered.Length==1&&Equals(filtered[0].Tag,"game-mode"),"Tweak filter did not narrow the list.");
            Assert(Field<HashSet<string>>("chosen").SetEquals(previous),"Filtering altered the selected settings.");
            var revealSelection=Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Reveal selection":"Показать выбранное"));
            Assert(revealSelection.Visibility==Visibility.Visible,"Filtered selection needs a reveal action.");
            revealSelection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            var revealed=Descendants<CheckBox>(Field<StackPanel>("body")).Where(c=>c.Tag is string && c.IsChecked==true).Select(c=>(string)c.Tag);
            Assert(previous.SetEquals(revealed),"Revealing filtered tweaks lost settings.");
            typeof(Shell).GetField("selectedTweaksOnly",Private).SetValue(window,false);
            typeof(Shell).GetField("tweakQuery",Private).SetValue(window,String.Empty);
            Call("Go","privacy");panel=Field<StackPanel>("body");
            var privacy=Descendants<CheckBox>(panel).Where(c=>c.Tag is string).ToArray();
            Assert(privacy.Length>=3&&privacy.All(c=>ProfileEngine.Category((string)c.Tag,true)=="Privacy"),"Privacy page includes unrelated settings or lacks controls.");
            var privacyAvailable=privacy.FirstOrDefault(c=>c.IsEnabled);
            if(privacyAvailable!=null)privacyAvailable.IsChecked=true;
            Assert(Field<HashSet<string>>("chosen").SetEquals(previous),"Privacy selection altered the optimization profile.");
            Call("Go","software");panel=Field<StackPanel>("body");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"WinGet history":"История WinGet")),"WinGet history action missing.");
            Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Developer tools":"Набор разработчика")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(Field<HashSet<string>>("packages").SetEquals(SoftwareEngine.DeveloperPreset()),"Developer starter package selection failed.");
            Assert(Descendants<CheckBox>(Field<StackPanel>("body")).Any(c=>Equals(c.Tag,"Rustlang.Rustup")&&c.IsChecked==false),"Optional Rust package missing or preselected.");
            var softwareBody=Field<StackPanel>("body");
            var query=Descendants<TextBox>(softwareBody).Single(x=>Equals(x.Tag,"package-search"));
            query.Text="firefoX";Pump();
            var visibleApps=Descendants<CheckBox>(softwareBody).Where(c=>SoftwareEngine.Ids.Contains(c.Tag as string)&&c.IsVisible).ToArray();
            Assert(visibleApps.Length==1 && Equals(visibleApps[0].Tag,"Mozilla.Firefox"),"Package filtering failed.");
            visibleApps[0].IsChecked=true;
            query.Text="";
            var selectedOnly=Descendants<CheckBox>(softwareBody).Single(c=>Equals(c.Tag,"only-selected"));
            selectedOnly.IsChecked=true;Pump();
            Assert(Descendants<CheckBox>(softwareBody).Count(c=>SoftwareEngine.Ids.Contains(c.Tag as string)&&c.IsVisible)==5,"Filtered selection lost packages.");
            selectedOnly.IsChecked=false;visibleApps[0].IsChecked=false;Pump();
            Assert(Descendants<Button>(softwareBody).Any(b=>Equals(b.Content,english?"Check WinGet":"Проверить WinGet")),"Missing source check.");
            if(!english)CaptureHostedView("WINLUMA_CAPTURE_SOFTWARE","WinGet catalog");
            else {
                double savedWidth=window.Width;
                window.Width=820;Pump();window.UpdateLayout();
                CaptureHostedView("WINLUMA_CAPTURE_SOFTWARE_LIGHT","compact light WinGet catalog");
                window.Width=savedWidth;Pump();
            }
        }

        private static StorageCleanupCandidate CleanupFixture(string name,string category,long size)
        {
            var candidate=new StorageCleanupCandidate();
            foreach(var value in new Dictionary<string,object>{
                {"Path",Path.Combine(Path.GetTempPath(),name)}, {"Category",category}, {"SizeBytes",size},
                {"LastWriteUtc",DateTime.UtcNow.AddDays(-21)}
            })typeof(StorageCleanupCandidate).GetProperty(value.Key).SetValue(candidate,value.Value,null);
            return candidate;
        }

        private static StorageCleanupDestination CleanupDestinationFixture(string root,Guid id,uint serial,long free)
        {
            var snapshot=new FileSystemCheckSnapshot();
            foreach(var value in new Dictionary<string,object>{
                {"Root",root},{"VolumeId",id},{"SerialNumber",serial},{"Kind",DriveType.Fixed},{"FileSystem","NTFS"},{"CapacityBytes",8L*1024*1024*1024}
            })typeof(FileSystemCheckSnapshot).GetProperty(value.Key).SetValue(snapshot,value.Value,null);
            return (StorageCleanupDestination)Activator.CreateInstance(typeof(StorageCleanupDestination),Private,null,
                new object[]{snapshot,root+"Winquora-Cleanup-fixture",free},null);
        }

        private static void CleanupSelection(bool english)
        {
            var first=CleanupFixture("winluma-ui-fixture-a.tmp","Temp",4096);
            var second=CleanupFixture("winluma-ui-fixture-b.tmp","Temp",8192);
            var third=CleanupFixture("winluma-ui-fixture-c.cache","Shader",16384);
            var fourth=CleanupFixture("winluma-ui-fixture-d.db","Thumbnail",32768);
            var preview=(StorageCleanupPreview)Activator.CreateInstance(typeof(StorageCleanupPreview),Private,null,
                new object[]{new[]{first,second,third,fourth}},null);
            typeof(StorageCleanupPreview).GetProperty("TotalBytes").SetValue(preview,61440L,null);
            typeof(StorageCleanupPreview).GetProperty("FreeBytes").SetValue(preview,1073741824L,null);
            typeof(StorageCleanupPreview).GetProperty("BackupDirectory").SetValue(preview,Path.Combine(Path.GetTempPath(),"winluma-ui-fixture-backup"),null);
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,preview);
            var selected=Field<HashSet<StorageCleanupCandidate>>("cleanupSelected");selected.Clear();
            Call("Go","storage");Pump();var panel=Field<StackPanel>("body");
            Func<Button> review=()=>Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Review and clean…":"Просмотр и очистка…"));
            Assert(!review().IsEnabled&&selected.Count==0,"Cleanup must begin with no selected files.");
            var boxes=Descendants<CheckBox>(panel).Where(c=>System.Windows.Automation.AutomationProperties.GetName(c).Contains("winluma-ui-fixture-")).ToArray();
            Assert(boxes.Length==4&&boxes.All(b=>b.IsChecked==false),"Missing explicit cleanup choices.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Explorer thumbnail cache":"Кэш эскизов Проводника")),"Thumbnail cleanup category missing.");
            boxes.Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==first.Path).IsChecked=true;
            Assert(selected.SetEquals(new[]{first})&&review().IsEnabled==StorageCleanup.CanMutate,"Single cleanup selection or elevation gate failed.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text.StartsWith(english?"Estimated space required for largest temporary backup and reserve: ":"Оценка необходимого места для наибольшей временной копии и резерва: ")),"Cleanup workspace estimate missing.");
            var progressSnapshot=new StorageCleanupScanProgress();
            foreach(var value in new Dictionary<string,object>{{"Category","Thumbnail"},{"ExaminedCount",9},{"SkippedCount",5},{"CandidateCount",4},{"TotalBytes",61440L}})
                typeof(StorageCleanupScanProgress).GetProperty(value.Key).SetValue(progressSnapshot,value.Value,null);
            string progressText=(string)typeof(Shell).GetMethod("CleanupProgressText",Private).Invoke(window,new object[]{progressSnapshot});
            Assert(progressText.Contains(english?"Explorer thumbnail cache":"Кэш эскизов Проводника")&&progressText.Contains("9")&&progressText.Contains("5")&&progressText.Contains("4"),"Actual cleanup scan progress is missing counts or category.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Local volumes":"Локальные тома")),"Missing live storage volume overview.");
            var volumesToggle=Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Hide volumes":"Свернуть"));
            volumesToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!Field<bool>("storageVolumesExpanded"),"Volume overview did not collapse.");
            volumesToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(Field<bool>("storageVolumesExpanded"),"Volume overview did not expand.");
            string checkLabel=english?"Check file system":"Проверить файловую систему";
            var volumeClock=Stopwatch.StartNew();
            while(!Descendants<Button>(panel).Any(b=>Equals(b.Content,checkLabel))&&volumeClock.Elapsed.TotalSeconds<30){Pump();Thread.Sleep(20);}
            var checkButtons=Descendants<Button>(panel).Where(b=>Equals(b.Content,checkLabel)).ToArray();
            Assert(checkButtons.Length>0,"Per-volume read-only filesystem check entry point is missing.");
            if(FileSystemCheck.Administrator)Assert(checkButtons.Any(b=>b.IsEnabled),"Elevated ready volume did not offer read-only filesystem check.");
            else{
                Assert(checkButtons.All(b=>!b.IsEnabled),"A standard user can launch an administrative filesystem check.");
                Assert(Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Read-only check requires administrator access.":"Проверка без исправлений требует прав администратора.")),"Missing filesystem-check permission explanation.");
            }
            string trimLabel=english?"Device TRIM status":"TRIM устройства";
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,trimLabel)&&b.IsEnabled&&
                System.Windows.Automation.AutomationProperties.GetName(b).StartsWith(trimLabel+" ",StringComparison.Ordinal)),
                "Ready local volume lacks accessible read-only TRIM descriptor entry point.");
            string layoutLabel=english?"Disk layout":"Расположение на дисках";
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,layoutLabel)&&b.IsEnabled&&
                System.Windows.Automation.AutomationProperties.GetName(b).StartsWith(layoutLabel+" ",StringComparison.Ordinal)),
                "Ready local volume lacks accessible read-only disk layout entry point.");
            var dirtyFixture=HealthFixture<StorageVolumeInfo>(new Dictionary<string,object>{
                {"Name",@"T:\"},{"Kind",DriveType.Fixed},{"Format","NTFS"},{"TotalBytes",1073741824L},
                {"FreeBytes",536870912L},{"AvailableBytes",536870912L}});
            var dirtyRow=new StackPanel();Call("AddVolumeDirtyCheck",dirtyRow,dirtyFixture);
            string dirtyLabel=english?"Filesystem dirty flag":"Флаг состояния файловой системы";
            Assert(Descendants<Button>(dirtyRow).Single(b=>Equals(b.Content,dirtyLabel)).IsEnabled&&
                System.Windows.Automation.AutomationProperties.GetName(Descendants<Button>(dirtyRow).Single())==dirtyLabel+@" T:\",
                "Eligible NTFS fixture lacks the exact accessible read-only dirty flag action.");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Analyze large files":"Анализ больших файлов")),"Missing read-only large-file tool.");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Storage events":"События накопителей")),"Missing read-only storage event diagnostics.");
            var categoryButtons=Descendants<Button>(panel).Where(b=>Equals(b.Content,english?"Select category":"Выбрать категорию")).ToArray();
            Assert(categoryButtons.Length==3,"Missing category selection controls.");
            foreach(var button in categoryButtons)button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(selected.Count==4&&Descendants<TextBlock>(panel).Any(t=>t.Text.StartsWith(english?"Selected: 4":"Выбрано: 4")),"Cleanup category selection count did not update.");
            foreach(var button in Descendants<Button>(panel).Where(b=>Equals(b.Content,english?"Clear category":"Снять выбор")).ToArray())button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!review().IsEnabled&&selected.Count==0,"Clearing cleanup choices failed.");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Choose backup volume…":"Выбрать другой том для копий…")),"Missing explicit alternate archive chooser.");
            var volumeId=new Guid("fa83b791-4343-4fd5-9db3-6ecbe4be0871");
            var destination=CleanupDestinationFixture(@"Q:\",volumeId,0x12345678,2L*1024*1024*1024);
            var equivalent=CleanupDestinationFixture(@"Q:\",volumeId,0x12345678,1L*1024*1024*1024);
            var remapped=CleanupDestinationFixture(@"R:\",volumeId,0x12345678,2L*1024*1024*1024);
            var changed=CleanupDestinationFixture(@"Q:\",volumeId,0x12345679,2L*1024*1024*1024);
            var matches=typeof(Shell).GetMethod("SameCleanupDestination",BindingFlags.Static|BindingFlags.NonPublic);
            Assert((bool)matches.Invoke(null,new object[]{destination,equivalent})&&
                !(bool)matches.Invoke(null,new object[]{destination,remapped})&&!(bool)matches.Invoke(null,new object[]{destination,changed}),
                "Destination identity accepted a remapped volume or rejected an equivalent snapshot.");
            boxes.Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==first.Path).IsChecked=true;
            Call("SetCleanupDestination",destination);Pump();
            Assert(Object.ReferenceEquals(Field<StorageCleanupDestination>("cleanupDestination"),destination)&&
                Field<StorageCleanupPreview>("cleanupPreview")==null&&selected.Count==0,"Choosing a destination did not invalidate the prior preview and selection.");
            typeof(StorageCleanupPreview).GetProperty("Destination").SetValue(preview,destination,null);
            typeof(StorageCleanupPreview).GetProperty("BackupDirectory").SetValue(preview,destination.BackupDirectory,null);
            typeof(StorageCleanupPreview).GetProperty("BackupFreeBytes").SetValue(preview,destination.FreeBytes,null);
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,preview);
            Call("Go","storage");Pump();panel=Field<StackPanel>("body");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(destination.BackupDirectory))&&
                Descendants<TextBlock>(panel).Any(t=>t.Text.StartsWith(english?"Available on source volume at scan: ":"Доступно на исходном томе при сканировании: "))&&
                Descendants<TextBlock>(panel).Any(t=>t.Text.StartsWith(english?"Available on backup volume at scan: ":"Доступно на томе резервных копий при сканировании: ")),
                "Separate backup folder and source/destination space snapshots are missing.");
            Descendants<CheckBox>(panel).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==first.Path).IsChecked=true;
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text.StartsWith(english?"Required source-volume journal reserve: ":"Необходимый резерв исходного тома для журнала: ")&&t.Text.Contains((4.0).ToString("N2"))),
                "Separate source-volume journal reserve estimate is missing.");
            var separateResult=new StorageCleanupResult();
            foreach(var value in new Dictionary<string,object>{
                {"Items",new StorageCleanupHistoryItem[0]},{"UsesSeparateVolume",true},{"DestinationRoot",destination.Root},
                {"FreeBytesBefore",1073741824L},{"FreeBytesAfter",1073745920L},
                {"BackupFreeBytesBefore",2147483648L},{"BackupFreeBytesAfter",2147483584L}
            })typeof(StorageCleanupResult).GetProperty(value.Key).SetValue(separateResult,value.Value,null);
            string report=(string)typeof(Shell).GetMethod("FormatCleanupResult",Private).Invoke(window,new object[]{separateResult});
            Assert(report.Contains(destination.Root)&&report.Contains(english?"Available space on source volume before":"Свободное место на исходном томе до")&&
                report.Contains(english?"Available space on backup volume before":"Свободное место на томе копий до"),"Separate source/destination accounting is missing in cleanup results.");
            typeof(Shell).GetField("cleanupDestinationUnavailable",Private).SetValue(window,true);
            Call("Go","storage");Pump();panel=Field<StackPanel>("body");
            Assert(!review().IsEnabled&&!Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Scan files":"Сканировать файлы")).IsEnabled,
                "An unavailable backup destination still permits scanning or cleanup review.");
            Call("SetCleanupDestination",new object[]{null});Pump();
            Assert(Field<StorageCleanupDestination>("cleanupDestination")==null&&Field<StorageCleanupPreview>("cleanupPreview")==null&&
                selected.Count==0&&!Field<bool>("cleanupDestinationUnavailable"),"Returning to the local archive did not clear the stale destination and preview.");
            var historyPanel=new StackPanel();
            var restored=new StorageCleanupHistoryItem { State="Restored",Path=first.Path,BackupPath=first.Path+".gz",SizeBytes=4096,BackupBytes=64,CanReviewRelease=true };
            var removed=new StorageCleanupHistoryItem { State="Removed",Path=second.Path,BackupPath=second.Path+".gz",SizeBytes=8192,BackupBytes=72,CanRestore=true };
            var released=new StorageCleanupHistoryItem { State="Released",Path=third.Path,BackupPath=third.Path+".gz",SizeBytes=16384,BackupBytes=128 };
            var invalid=new StorageCleanupHistoryItem { State="BackupUnavailable",Path=fourth.Path,CanRestore=false,CanReviewRelease=false };
            var disconnectedRestore=new StorageCleanupHistoryItem { State="Removed",Path=third.Path,CanRestore=true,ArchiveVolumeId=volumeId,
                ArchiveVolumeSerial=0x12345678,ArchiveVolumeUnavailable=true };
            var disconnectedRelease=new StorageCleanupHistoryItem { State="Restored",Path=fourth.Path,CanReviewRelease=true,ArchiveVolumeId=volumeId,
                ArchiveVolumeSerial=0x12345678,ArchiveVolumeUnavailable=true };
            var historyFixtures=new[]{restored,removed,released,invalid,disconnectedRestore,disconnectedRelease};
            foreach(var item in historyFixtures)typeof(StorageCleanupHistoryItem).GetProperty("CanVerifyBackup").SetValue(item,true,null);
            Call("RenderCleanupHistorySession",historyPanel,historyFixtures);
            var releaseButtons=Descendants<Button>(historyPanel).Where(b=>Equals(b.Content,english?"Release restored backup…":"Удалить архив восстановления…")).ToArray();
            Assert(releaseButtons.Length==1&&releaseButtons[0].IsEnabled==StorageCleanup.CanMutate,"Only a finalized redundant backup should offer archive release with the correct elevation gate.");
            Assert(Descendants<Button>(historyPanel).Count(b=>Equals(b.Content,english?"Restore…":"Восстановить…"))==1,"Only the removed fixture should offer restoration.");
            var finalizePanel=new StackPanel();
            Call("RenderCleanupHistorySession",finalizePanel,new[]{new StorageCleanupHistoryItem{State="RestorePending",Path=first.Path,BackupPath=first.Path+".gz",CanRestore=true},
                new StorageCleanupHistoryItem{State="RestoredOriginalMissing",Path=second.Path,BackupPath=second.Path+".gz"}});
            Assert(Descendants<Button>(finalizePanel).Count(b=>Equals(b.Content,english?"Finalize restore…":"Завершить восстановление…"))==1&&
                !Descendants<Button>(finalizePanel).Any(b=>Equals(b.Content,english?"Restore…":"Восстановить…")||Equals(b.Content,english?"Release restored backup…":"Удалить архив восстановления…")),
                "Interrupted cleanup restoration offers only finalization and the finalized missing original offers no file mutation.");
            var verifyButtons=Descendants<Button>(historyPanel).Where(b=>Equals(b.Content,english?"Verify backup…":"Проверить копию…")).ToArray();
            Assert(verifyButtons.Length==2&&verifyButtons.All(b=>b.IsEnabled)&&verifyButtons.All(b=>
                System.Windows.Automation.AutomationProperties.GetName(b).Contains("winluma-ui-fixture-")),
                "Read-only backup verification should be accessible for retained available records regardless of elevation, excluding released or unavailable records.");
            Assert(Descendants<TextBlock>(historyPanel).Any(t=>t.Text.StartsWith(english?"Archive volume unavailable: ":"Том архива недоступен: ")&&
                t.Text.Contains(volumeId.ToString("D"))),"Disconnected journal volume identity is missing.");
            var unavailableOriginal=new StorageCleanupHistoryItem { State="SourceVolumeUnavailable",Path=first.Path,BackupPath=first.Path+".gz",
                SourceVolumeId=volumeId,ArchivePresent=true };
            typeof(StorageCleanupHistoryItem).GetProperty("CanVerifyBackup").SetValue(unavailableOriginal,true,null);
            var unavailablePanel=new StackPanel();
            Call("RenderCleanupHistorySession",unavailablePanel,new[]{unavailableOriginal});
            Assert(Descendants<TextBlock>(unavailablePanel).Any(t=>t.Text.Contains(english?"Original volume unavailable":"Исходный том недоступен"))&&
                Descendants<Button>(unavailablePanel).Any(b=>Equals(b.Content,english?"Verify backup…":"Проверить копию…")&&b.IsEnabled)&&
                !Descendants<Button>(unavailablePanel).Any(b=>Equals(b.Content,english?"Restore…":"Восстановить…")),
                "An unavailable original volume should leave read-only archive verification available and hide restoration.");
            var restoreProgressText=(string)typeof(Shell).GetMethod("CleanupRestoreProgressText",Private)
                .Invoke(window,new object[]{StorageCleanupRestorePhase.StageFile,2,7});
            Assert(restoreProgressText==
                (english?"File 2 of 7. Staging file…":"Файл 2 из 7. Подготавливаем файл…"),
                "Restoration progress must show the correct selected-file position and current phase in both languages.");
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,null);
            Call("Go","recovery");Pump();panel=Field<StackPanel>("body");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Storage cleanup":"Очистка накопителей"))&&
                Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Services":"Службы")),"Missing recovery navigation for new modules.");
            var paths=Descendants<CheckBox>(panel).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==(english?"Include recorded local file paths":"Включить сохранённые локальные пути"));
            Assert(paths.IsChecked==false,"Recovery report should exclude recorded local paths by default.");
            var save=Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Save recovery status report…":"Сохранить отчёт восстановления…"));
            var clock=Stopwatch.StartNew();while(!save.IsEnabled&&clock.Elapsed.TotalSeconds<90){Pump();Thread.Sleep(30);}
            Assert(save.IsEnabled,"Recovery journal overview did not finish.");
            foreach(RecoveryModule module in Enum.GetValues(typeof(RecoveryModule)))
                Assert(Descendants<TextBlock>(panel).Any(t=>t.Text==RecoveryOverview.ModuleLabel(module,english)),"Missing recovery overview source: "+module);
            if(english)CaptureHostedView("WINLUMA_CAPTURE_RECOVERY","recovery overview");
            CleanupHistoryCancellation(english);
        }

        private static void CleanupHistoryCancellation(bool english)
        {
            var timeout=Stopwatch.StartNew();
            while(Field<Task<StorageCleanupHistoryItem[]>>("cleanupHistoryRead")!=null&&timeout.Elapsed.TotalSeconds<30){Pump();Thread.Sleep(20);}
            Assert(Field<Task<StorageCleanupHistoryItem[]>>("cleanupHistoryRead")==null,"Previous read-only cleanup history did not finish.");
            var pending=new TaskCompletionSource<StorageCleanupHistoryItem[]>();
            var cancellation=new CancellationTokenSource();
            typeof(Shell).GetField("cleanupHistoryRead",Private).SetValue(window,pending.Task);
            typeof(Shell).GetField("cleanupHistoryCancellation",Private).SetValue(window,cancellation);
            int token=Field<int>("revision");
            var first=new StackPanel();first.Children.Add(new TextBlock{Text="Fixture"});
            var second=new StackPanel();second.Children.Add(new TextBlock{Text="Fixture"});
            Call("LoadCleanupHistory",token,first);Call("LoadCleanupHistory",token,second);
            Assert(Object.ReferenceEquals(Field<Task<StorageCleanupHistoryItem[]>>("cleanupHistoryRead"),pending.Task),"History rerenders started another read.");
            Descendants<Button>(first).Single(b=>Equals(b.Content,english?"Cancel history read":"Отменить чтение журнала"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(cancellation.IsCancellationRequested,"History cancellation button did not signal the shared read.");
            pending.SetResult(new StorageCleanupHistoryItem[0]);Pump();
            foreach(var panel in new[]{first,second}){
                Assert(Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"History read cancelled.":"Чтение журнала отменено.")),"Cancelled history result did not remain visible.");
                Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Refresh history":"Обновить журнал")),"Cancelled history has no retry control.");
            }
            Assert(Field<Task<StorageCleanupHistoryItem[]>>("cleanupHistoryRead")==null,"Completed shared history task was retained.");
        }

        private static void CleanupCategoryAndCancellation(bool english)
        {
            var categories=Field<HashSet<string>>("cleanupScanCategories");
            var selected=Field<HashSet<StorageCleanupCandidate>>("cleanupSelected");
            var keys=new[]{"Temp","Shader","Thumbnail"};
            Assert(categories.SetEquals(keys),"Cleanup scan categories must default to all existing categories.");
            var file=CleanupFixture("winluma-category-fixture.tmp","Temp",4096);
            var preview=(StorageCleanupPreview)Activator.CreateInstance(typeof(StorageCleanupPreview),Private,null,
                new object[]{new[]{file}},null);
            typeof(StorageCleanupPreview).GetProperty("TotalBytes").SetValue(preview,file.SizeBytes,null);
            typeof(StorageCleanupPreview).GetProperty("BackupDirectory").SetValue(preview,Path.Combine(Path.GetTempPath(),"winluma-category-backup"),null);
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,preview);
            selected.Add(file);
            Call("Go","storage");Pump();
            Func<StackPanel> panel=()=>Field<StackPanel>("body");
            Func<string,CheckBox> option=key=>Descendants<CheckBox>(panel()).Single(box=>Equals(box.Tag,key));
            Func<Button> scan=()=>Descendants<Button>(panel()).Single(b=>Equals(b.Content,english?"Scan files":"Сканировать файлы"));
            Func<ComboBox> age=()=>Descendants<ComboBox>(panel()).Single(c=>System.Windows.Automation.AutomationProperties.GetName(c)==
                (english?"Minimum file age":"Минимальный возраст файлов"));
            Assert(keys.All(key=>option(key).IsChecked==true&&System.Windows.Automation.AutomationProperties.GetName(option(key)).StartsWith(
                english?"Scan category: ":"Сканировать категорию: "))&&Field<CancellationTokenSource>("cleanupScan")==null,
                "Cleanup categories are missing accessible default choices or started an automatic scan.");
            Assert(option("CrashDump").IsChecked==false,"Sensitive crash dump category must default to opt-out.");
            option("Shader").IsChecked=false;Pump();
            Assert(categories.SetEquals(new[]{"Temp","Thumbnail"})&&Field<StorageCleanupPreview>("cleanupPreview")==null&&selected.Count==0&&
                Field<CancellationTokenSource>("cleanupScan")==null,
                "Changing scan categories did not invalidate the file preview and selection.");
            Call("Go","storage");Pump();
            Assert(option("Temp").IsChecked==true&&option("Shader").IsChecked==false&&option("Thumbnail").IsChecked==true,
                "Explicit category selection was not retained across rerenders.");
            option("Temp").IsChecked=false;Pump();
            option("Thumbnail").IsChecked=false;Pump();
            Assert(categories.Count==0&&!scan().IsEnabled&&Descendants<TextBlock>(panel()).Any(t=>t.Text==
                (english?"Select at least one category.":"Выберите хотя бы одну категорию.")),"Empty category selection must block scanning.");
            foreach(string key in keys){option(key).IsChecked=true;Pump();}
            Assert(categories.SetEquals(keys)&&scan().IsEnabled,"Reselecting categories did not enable a new manual scan.");

            var destination=CleanupDestinationFixture(@"Q:\",new Guid("8cfa57ed-67da-4b83-9268-4c29acdf5d89"),0x12345678,2L*1024*1024*1024);
            Call("SetCleanupDestination",destination);Pump();
            typeof(StorageCleanupPreview).GetProperty("Destination").SetValue(preview,destination,null);
            typeof(StorageCleanupPreview).GetProperty("BackupDirectory").SetValue(preview,destination.BackupDirectory,null);
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,preview);
            selected.Add(file);
            var pendingDestination=new TaskCompletionSource<StorageCleanupDestination[]>();
            var destinationCancel=new CancellationTokenSource();
            typeof(Shell).GetField("cleanupDestinationRead",Private).SetValue(window,pendingDestination.Task);
            typeof(Shell).GetField("cleanupDestinationCancellation",Private).SetValue(window,destinationCancel);
            Call("Go","storage");Pump();Call("Go","storage");Pump();
            Assert(Object.ReferenceEquals(Field<Task<StorageCleanupDestination[]>>("cleanupDestinationRead"),pendingDestination.Task)&&
                keys.All(key=>!option(key).IsEnabled)&&!option("CrashDump").IsEnabled&&!age().IsEnabled&&!scan().IsEnabled,"Pending volume discovery was duplicated or left scan filters active.");
            Call("CompleteCleanupDestinationRead",pendingDestination.Task,destinationCancel,Field<int>("revision"));
            Descendants<Button>(panel()).Single(b=>Equals(b.Content,english?"Cancel volume discovery":"Отменить поиск томов"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(destinationCancel.IsCancellationRequested&&Descendants<TextBlock>(panel()).Any(t=>t.Text==
                (english?"Cancelling volume discovery…":"Отмена поиска томов…")),"Volume discovery cancel did not report its requested state.");
            // A late empty result would normally invalidate the previously selected volume.
            pendingDestination.SetResult(new StorageCleanupDestination[0]);Pump();
            Assert(Field<Task<StorageCleanupDestination[]>>("cleanupDestinationRead")==null&&
                Field<CancellationTokenSource>("cleanupDestinationCancellation")==null&&
                Object.ReferenceEquals(Field<StorageCleanupDestination>("cleanupDestination"),destination)&&
                Object.ReferenceEquals(Field<StorageCleanupPreview>("cleanupPreview"),preview)&&selected.SetEquals(new[]{file})&&
                !Field<bool>("cleanupDestinationUnavailable")&&Descendants<TextBlock>(panel()).Any(t=>t.Text==
                (english?"Volume discovery cancelled.":"Поиск томов отменён.")),
                "Cancelled volume discovery invalidated the existing destination or accepted a late result.");
            Call("SetCleanupDestination",new object[]{null});Pump();

            var pendingReview=new TaskCompletionSource<StorageCleanupHistoryItem>();
            var reviewCancel=new CancellationTokenSource();
            var verified=new StorageCleanupHistoryItem{State="Restored",Path=file.Path,BackupPath=file.Path+".gz",
                CanReviewRelease=true,CanReleaseBackup=true};
            typeof(Shell).GetField("cleanupReleaseReviewPath",Private).SetValue(window,verified.BackupPath);
            typeof(Shell).GetField("cleanupReleaseReviewRead",Private).SetValue(window,pendingReview.Task);
            typeof(Shell).GetField("cleanupReleaseReviewCancellation",Private).SetValue(window,reviewCancel);
            Call("Go","storage");Pump();Call("Go","storage");Pump();
            Assert(Object.ReferenceEquals(Field<Task<StorageCleanupHistoryItem>>("cleanupReleaseReviewRead"),pendingReview.Task)&&
                keys.All(key=>!option(key).IsEnabled)&&!option("CrashDump").IsEnabled&&!age().IsEnabled&&!scan().IsEnabled,"Pending backup review was duplicated or left scan filters active.");
            Call("CompleteCleanupBackupReview",pendingReview.Task,reviewCancel,Field<int>("revision"));
            Descendants<Button>(panel()).Single(b=>Equals(b.Content,english?"Cancel backup verification":"Отменить проверку архива"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(reviewCancel.IsCancellationRequested&&Descendants<TextBlock>(panel()).Any(t=>t.Text==
                (english?"Cancelling backup verification…":"Отмена проверки архива…")),"Backup review cancel did not report its requested state.");
            pendingReview.SetResult(verified);Pump();
            Assert(Field<Task<StorageCleanupHistoryItem>>("cleanupReleaseReviewRead")==null&&
                Field<CancellationTokenSource>("cleanupReleaseReviewCancellation")==null&&
                Field<string>("cleanupReleaseReviewPath")==null&&Descendants<TextBlock>(panel()).Any(t=>t.Text==
                (english?"Backup verification cancelled.":"Проверка архива отменена.")),
                "Cancelled archive review accepted late verification or retained its pending request.");
            Assert(keys.All(key=>option(key).IsEnabled)&&age().IsEnabled&&scan().IsEnabled,"Scan filters did not become available after cancelling review.");
            typeof(Shell).GetField("cleanupReleaseReviewNote",Private).SetValue(window,null);
        }

        private static void CleanupCrashDumpOptIn(bool english)
        {
            var categories=Field<HashSet<string>>("cleanupScanCategories");
            Assert(categories.SetEquals(new[]{"Temp","Shader","Thumbnail"}),"Crash dump cleanup must be opt-in.");
            var original=CleanupFixture("winluma-opt-in-fixture.tmp","Temp",4096);
            var before=(StorageCleanupPreview)Activator.CreateInstance(typeof(StorageCleanupPreview),Private,null,new object[]{new[]{original}},null);
            typeof(StorageCleanupPreview).GetProperty("TotalBytes").SetValue(before,4096L,null);
            typeof(StorageCleanupPreview).GetProperty("BackupDirectory").SetValue(before,Path.Combine(Path.GetTempPath(),"winluma-opt-in-backup"),null);
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,before);
            var chosen=Field<HashSet<StorageCleanupCandidate>>("cleanupSelected");chosen.Clear();chosen.Add(original);
            Call("Go","storage");Pump();var panel=Field<StackPanel>("body");
            Func<CheckBox> option=()=>Descendants<CheckBox>(Field<StackPanel>("body")).Single(b=>Equals(b.Tag,"CrashDump"));
            Assert(option().IsChecked==false&&System.Windows.Automation.AutomationProperties.GetName(option()).Contains(english?"optional":"дополнительно")&&
                Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(@"%LOCALAPPDATA%\CrashDumps")&&t.Text.Contains(english?"application memory":"память приложений")),
                "Crash dump opt-in control or diagnostic privacy explanation missing.");
            option().IsChecked=true;Pump();
            Assert(categories.Contains("CrashDump")&&Field<StorageCleanupPreview>("cleanupPreview")==null&&chosen.Count==0&&
                Field<CancellationTokenSource>("cleanupScan")==null,"Opting into crash dumps retained a stale preview or launched scanning.");
            var dump=CleanupFixture("winluma-opt-in-fixture.dmp","CrashDump",8192);
            var preview=(StorageCleanupPreview)Activator.CreateInstance(typeof(StorageCleanupPreview),Private,null,
                new object[]{new[]{dump},new[]{"Temp","Shader","Thumbnail","CrashDump"},14},null);
            typeof(StorageCleanupPreview).GetProperty("TotalBytes").SetValue(preview,8192L,null);
            typeof(StorageCleanupPreview).GetProperty("BackupDirectory").SetValue(preview,before.BackupDirectory,null);
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,preview);
            Call("Go","storage");Pump();panel=Field<StackPanel>("body");
            var file=Descendants<CheckBox>(panel).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==dump.Path);
            Assert(file.IsEnabled&&file.IsChecked==false&&chosen.Count==0&&
                Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Application crash dumps":"Дампы сбоев приложений")),
                "Crash dump candidate should be visible yet require explicit file selection.");
            var query=Descendants<TextBox>(panel).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==
                (english?"Search file name or path":"Поиск по имени или пути"));
            query.Text=".dmp";Pump();
            file=Descendants<CheckBox>(panel).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==dump.Path);
            Assert(file.IsChecked==false,"Finding a crash dump auto-selected it.");
            file.IsChecked=true;
            var reviewed=(StorageCleanupCandidate[])typeof(Shell).GetMethod("CleanupReviewSelection",Private).Invoke(window,new object[]{preview});
            Assert(reviewed.SequenceEqual(new[]{dump}),"Crash dump review omitted its explicitly selected exact identity.");
            query.Text="";Pump();
            option().IsChecked=false;Pump();
            Assert(categories.SetEquals(new[]{"Temp","Shader","Thumbnail"})&&Field<StorageCleanupPreview>("cleanupPreview")==null&&chosen.Count==0,
                "Unchecking crash dumps did not clear the reviewed preview and selection.");
        }

        private static void ScheduledStartupTaskSelection(bool english)
        {
            string title=english?"Scheduled Startup tasks":"Задачи автозагрузки Windows";
            string readLabel=english?"Read Startup tasks":"Прочитать задачи автозагрузки";
            string cancelLabel=english?"Cancel task read":"Отменить чтение задач";
            string openLabel=english?"Open Task Scheduler":"Открыть Планировщик заданий";
            Func<Border> card=()=>Field<StackPanel>("body").Children.OfType<Border>().Single(x=>Descendants<TextBlock>(x).Any(t=>t.Text==title));
            Call("Go","startup");Pump();
            Assert(Field<Task<ScheduledStartupInventory>>("startupTaskRead")==null&&
                Descendants<Button>(card()).Single(b=>Equals(b.Content,readLabel)).IsEnabled&&
                Descendants<Button>(card()).Single(b=>Equals(b.Content,openLabel)).IsEnabled,
                "Scheduled task inventory must read and open Task Scheduler only on explicit request.");
            var boot=HealthFixture<ScheduledStartupTrigger>(new Dictionary<string,object>{{"Kind","BootTrigger"},{"Enabled",true}});
            var logon=HealthFixture<ScheduledStartupTrigger>(new Dictionary<string,object>{{"Kind","LogonTrigger"},{"Enabled",true},{"LogonUser",ScheduledTaskPrincipal.CurrentUser}});
            var action=HealthFixture<ScheduledStartupAction>(new Dictionary<string,object>{{"Kind","Exec"},{"ExecPath",@"C:\fixture\app.exe"}});
            var entries=Enumerable.Range(0,10).Select(i=>HealthFixture<ScheduledStartupEntry>(new Dictionary<string,object>{
                {"Path",@"\Fixture\Task"+i.ToString("D2")},{"Name","Task"+i.ToString("D2")},
                {"Classification",i==9?ScheduledStartupClassification.Unclassified:ScheduledStartupClassification.BootOrLogon},
                {"Enabled",i!=9},{"State",3},{"LastRunLocal",new DateTime(2026,1,2,3,4,5)},
                {"NextRunLocal",new DateTime(2026,1,3,4,5,6)},{"LastResult",7u},
                {"Principal",i==0?ScheduledTaskPrincipal.CurrentUser:i==9?ScheduledTaskPrincipal.Unknown:ScheduledTaskPrincipal.System},
                {"RunLevel","LeastPrivilege"},{"Triggers",new[]{i==0?logon:boot}},{"Actions",new[]{action}},{"Incomplete",i==9}
            })).ToArray();
            var snapshot=HealthFixture<ScheduledStartupInventory>(new Dictionary<string,object>{
                {"Status",ScheduledStartupStatus.Partial},{"ObservedUtc",DateTime.UtcNow},{"FoldersReviewed",4},{"TasksReviewed",13},
                {"OtherTasks",3},{"UnclassifiedTasks",2},{"IncompleteTasks",3},{"InaccessibleFolders",1},{"LimitReached",true},{"Entries",entries}});
            typeof(Shell).GetField("startupTaskSnapshot",Private).SetValue(window,snapshot);
            Call("Go","startup");Pump();var view=card();
            Func<string,bool> text=value=>Descendants<TextBlock>(view).Any(t=>t.Text.Contains(value));
            Assert(text(english?"Inventory is partial.":"Список неполный.")&&
                text(english?"Folders reviewed: 4 · Tasks reviewed: 13 · Other tasks: 3":"Проверено папок: 4 · Проверено задач: 13 · Прочие задачи: 3")&&
                text(english?"Unclassified: 2 · Incomplete entries: 3 · Inaccessible folders: 1":"Неклассифицированные: 2 · Неполные записи: 3 · Недоступные папки: 1")&&
                text(english?"The read reached a limit. Coverage is incomplete.":"Достигнут предел чтения. Покрытие неполное."),
                "Scheduled task inventory omitted partial or observed counts.");
            Assert(text(entries[0].Path)&&text(english?"Enabled: Yes":"Включена: Да")&&text(english?"State (Windows code): 3":"Состояние (код Windows): 3")&&
                text(english?"Principal: Current user":"Учетная запись: Текущий пользователь")&&text("LogonTrigger")&&
                text(@"Exec · C:\fixture\app.exe")&&text("0x00000007")&&text("2026-01-02 03:04:05"),
                "Scheduled task UI omitted exact task identity, observed state, principal, trigger or executable path.");
            Assert(!text("Arguments:")&&!text("Аргументы:"),"Scheduled task UI exposes action arguments.");
            Assert(text(english?"Matching: 10 of 10 · Page 1/2":"Совпадений: 10 из 10 · Страница 1/2")&&
                text(entries[7].Path)&&!text(entries[8].Path),"Scheduled startup task first page is not bounded.");
            var next=Descendants<Button>(view).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==(english?"Next tasks":"Следующие задачи"));
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(text(entries[8].Path)&&text(entries[9].Path)&&!text(entries[0].Path)&&
                text(english?"Matching: 10 of 10 · Page 2/2":"Совпадений: 10 из 10 · Страница 2/2"),"Task pagination omitted the final entries.");
            var searchBox=Descendants<TextBox>(view).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==
                (english?"Search tasks by name or path":"Поиск задачи по имени или пути"));
            searchBox.Text="task00";Pump();
            Assert(text(entries[0].Path)&&!text(entries[8].Path)&&
                text(english?"Matching: 1 of 10 · Page 1/1":"Совпадений: 1 из 10 · Страница 1/1")&&
                Object.ReferenceEquals(searchBox,Descendants<TextBox>(view).Single()),"Task path/name filtering lost focus or matching identity.");
            Assert(Descendants<Button>(view).Count()==5&&Descendants<Button>(view).Any(b=>
                System.Windows.Automation.AutomationProperties.GetName(b)==
                    (english?"Inspect file signature ":"Проверить подпись файла ")+@"C:\fixture\app.exe"),
                "Read-only task card should offer the exact direct executable signature check with no task actions.");
            typeof(Shell).GetField("startupTaskSnapshot",Private).SetValue(window,null);
            typeof(Shell).GetField("startupTaskQuery",Private).SetValue(window,"");
            var pending=new TaskCompletionSource<ScheduledStartupInventory>();var source=new CancellationTokenSource();
            typeof(Shell).GetField("startupTaskRead",Private).SetValue(window,pending.Task);
            typeof(Shell).GetField("startupTaskCancellation",Private).SetValue(window,source);
            Call("Go","startup");Pump();Call("Go","startup");Pump();view=card();
            Assert(Object.ReferenceEquals(Field<Task<ScheduledStartupInventory>>("startupTaskRead"),pending.Task)&&
                !Descendants<Button>(view).Single(b=>Equals(b.Content,readLabel)).IsEnabled,"Pending task inventory was duplicated.");
            Call("CompleteStartupTaskRead",pending.Task,source);
            Descendants<Button>(view).Single(b=>Equals(b.Content,cancelLabel)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(source.IsCancellationRequested,"Scheduled task cancellation did not signal the reader.");
            typeof(ScheduledStartupInventory).GetProperty("Status").SetValue(snapshot,ScheduledStartupStatus.Cancelled,null);
            pending.SetResult(snapshot);Pump();view=card();
            Assert(Field<Task<ScheduledStartupInventory>>("startupTaskRead")==null&&Field<CancellationTokenSource>("startupTaskCancellation")==null&&
                Descendants<TextBlock>(view).Any(t=>t.Text==(english?"Task read cancelled.":"Чтение задач отменено."))&&
                Descendants<Button>(view).Single(b=>Equals(b.Content,readLabel)).IsEnabled,
                "Cancelled task inventory did not retain status and restore refresh availability.");
            typeof(Shell).GetField("startupTaskSnapshot",Private).SetValue(window,null);
            typeof(Shell).GetField("startupTaskNote",Private).SetValue(window,null);
        }

        private static void StartupFolderSelection(bool english)
        {
            Call("Go","startup");Pump();var panel=Field<StackPanel>("body");
            Assert(Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Review startup performance":"Ускорить загрузку Windows")),"Startup review entry missing.");
            string refresh=english?"Read Startup folder":"Прочитать папку автозагрузки";
            Assert(Field<Task<StartupFolderSnapshot>>("startupFolderRead")==null&&
                Descendants<Button>(panel).Single(b=>Equals(b.Content,refresh)).IsEnabled,
                "Startup folder inventory should only read on explicit request.");
            var registered=HealthFixture<StartupFolderEntry>(new Dictionary<string,object>{
                {"Name","fixture-one.lnk"},{"Path",@"C:\fixture\Startup\fixture-one.lnk"},{"State",StartupFolderState.Registered},{"CanDisable",true},
                {"SizeBytes",2048L},{"LastWriteUtc",new DateTime(2026,1,2,3,4,5,DateTimeKind.Utc)}});
            var disabled=HealthFixture<StartupFolderEntry>(new Dictionary<string,object>{
                {"Name","fixture-two.url"},{"Path",@"C:\fixture\Startup\fixture-two.url"},{"BackupPath",@"C:\fixture\Backups\1234567890abcdef1234567890abcdef.held"},
                {"BackupId","1234567890abcdef1234567890abcdef"},{"JournalVerified",true},{"State",StartupFolderState.Disabled},{"CanRestore",true},
                {"SizeBytes",124L},{"LastWriteUtc",new DateTime(2026,1,2,3,4,5,DateTimeKind.Utc)}});
            var conflict=HealthFixture<StartupFolderEntry>(new Dictionary<string,object>{
                {"Name","fixture-conflict.lnk"},{"Path",@"C:\fixture\Startup\fixture-conflict.lnk"},{"State",StartupFolderState.Conflict},
                {"CanRestore",true},{"CanDisable",true}});
            var unavailable=HealthFixture<StartupFolderEntry>(new Dictionary<string,object>{
                {"Name","fixture-unavailable.lnk"},{"Path",@"C:\fixture\Startup\fixture-unavailable.lnk"},{"State",StartupFolderState.Unavailable},
                {"CanRestore",true},{"CanDisable",true}});
            var snapshot=HealthFixture<StartupFolderSnapshot>(new Dictionary<string,object>{
                {"Root",@"C:\fixture\Startup"},{"BackupDirectory",@"C:\fixture\Backups"},{"IsAvailable",true},
                {"Entries",new[]{registered,disabled,conflict,unavailable}}});
            typeof(Shell).GetField("startupFolderSnapshot",Private).SetValue(window,snapshot);
            Call("Go","startup");Pump();panel=Field<StackPanel>("body");
            string disable=english?"Disable shortcut…":"Отключить ярлык…";
            string restore=english?"Restore shortcut…":"Восстановить ярлык…";
            var disableButton=Descendants<Button>(panel).Single(b=>Equals(b.Content,disable));
            var restoreButton=Descendants<Button>(panel).Single(b=>Equals(b.Content,restore));
            Assert(disableButton.IsEnabled==StartupFolderManager.CanMutate&&restoreButton.IsEnabled==StartupFolderManager.CanMutate&&
                System.Windows.Automation.AutomationProperties.GetName(disableButton).Contains(registered.Path)&&
                System.Windows.Automation.AutomationProperties.GetName(restoreButton).Contains(disabled.Path),
                "Startup Folder action gates permit conflicts or omit exact accessible path labels.");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(disabled.BackupPath))&&
                Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(english?"Current user registrations (Run)":"Записи текущего пользователя (Run)")),
                "Startup Folder backup path or existing Run inventory missing.");
            if(english&&!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("WINLUMA_CAPTURE_STARTUP_FOLDER"))){
                var heading=Descendants<TextBlock>(panel).Single(t=>t.Text=="Current-user Startup folder");
                var viewport=Field<ScrollViewer>("scroll");
                window.UpdateLayout();
                viewport.ScrollToVerticalOffset(Math.Max(0,heading.TranslatePoint(new Point(0,0),panel).Y-12));
                Pump();
                CaptureHostedView("WINLUMA_CAPTURE_STARTUP_FOLDER","Startup folder fixture");
                viewport.ScrollToTop();
            }
            var pending=new TaskCompletionSource<StartupFolderSnapshot>();var source=new CancellationTokenSource();
            typeof(Shell).GetField("startupFolderSnapshot",Private).SetValue(window,null);
            typeof(Shell).GetField("startupFolderRead",Private).SetValue(window,pending.Task);
            typeof(Shell).GetField("startupFolderCancellation",Private).SetValue(window,source);
            Call("Go","startup");Pump();panel=Field<StackPanel>("body");
            Call("CompleteStartupFolderRead",pending.Task,source);
            Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Cancel Startup folder read":"Отменить чтение папки"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(source.IsCancellationRequested,"Startup Folder cancellation did not signal the pending request.");
            pending.SetResult(snapshot);Pump();panel=Field<StackPanel>("body");
            Assert(Field<Task<StartupFolderSnapshot>>("startupFolderRead")==null&&Field<StartupFolderSnapshot>("startupFolderSnapshot")==null&&
                Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Startup folder read cancelled.":"Чтение папки отменено.")),
                "Cancelled Startup Folder inventory accepted stale results.");
            typeof(Shell).GetField("startupFolderNote",Private).SetValue(window,null);
        }

        private static void CleanupCandidateFiltering(bool english)
        {
            var a=CleanupFixture("winluma-filter-alpha.tmp","Temp",4096);
            var b=CleanupFixture("winluma-filter-beta.tmp","Temp",8192);
            var c=CleanupFixture("winluma-filter-gamma.tmp","Temp",16384);
            typeof(StorageCleanupCandidate).GetProperty("LastWriteUtc").SetValue(a,DateTime.UtcNow.AddDays(-20),null);
            typeof(StorageCleanupCandidate).GetProperty("LastWriteUtc").SetValue(b,DateTime.UtcNow.AddDays(-40),null);
            typeof(StorageCleanupCandidate).GetProperty("LastWriteUtc").SetValue(c,DateTime.UtcNow.AddDays(-30),null);
            var preview=(StorageCleanupPreview)Activator.CreateInstance(typeof(StorageCleanupPreview),Private,null,new object[]{new[]{a,b,c}},null);
            typeof(StorageCleanupPreview).GetProperty("TotalBytes").SetValue(preview,28672L,null);
            typeof(StorageCleanupPreview).GetProperty("FreeBytes").SetValue(preview,2L*1024*1024*1024,null);
            typeof(StorageCleanupPreview).GetProperty("ExaminedCount").SetValue(preview,14,null);
            typeof(StorageCleanupPreview).GetProperty("SkippedCount").SetValue(preview,11,null);
            typeof(StorageCleanupPreview).GetProperty("BackupDirectory").SetValue(preview,Path.Combine(Path.GetTempPath(),"winluma-filter-backup"),null);
            typeof(Shell).GetField("cleanupScannedAt",Private).SetValue(window,DateTime.Now);
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,preview);
            var selected=Field<HashSet<StorageCleanupCandidate>>("cleanupSelected");selected.Clear();
            Call("Go","storage");Pump();var panel=Field<StackPanel>("body");
            Func<CheckBox[]> files=()=>Descendants<CheckBox>(panel).Where(x=>System.Windows.Automation.AutomationProperties.GetName(x).Contains("winluma-filter-")).ToArray();
            Func<string,CheckBox> file=path=>files().Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)==path);
            var query=Descendants<TextBox>(panel).Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)==(english?"Search file name or path":"Поиск по имени или пути"));
            var sort=Descendants<ComboBox>(panel).Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)==(english?"Sort files":"Сортировка файлов"));
            var only=Descendants<CheckBox>(panel).Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)==(english?"Selected files only":"Только выбранные файлы"));
            var export=Descendants<Button>(panel).Single(x=>Equals(x.Content,english?"Save selected plan…":"Сохранить выбранный план…"));
            Assert(files().Select(x=>System.Windows.Automation.AutomationProperties.GetName(x)).SequenceEqual(new[]{c.Path,b.Path,a.Path})&&
                files().All(x=>x.IsChecked==false)&&!export.IsEnabled,"Default largest-first sort or empty selection gate is incorrect.");
            file(a.Path).IsChecked=true;
            query.Text="beta";Pump();
            Assert(Object.ReferenceEquals(query,Descendants<TextBox>(panel).Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)==(english?"Search file name or path":"Поиск по имени или пути")))&&
                files().Length==1&&file(b.Path).IsChecked==false&&selected.SetEquals(new[]{a}),
                "Filtering rebuilt the input, auto-selected matching paths or discarded hidden selection.");
            Descendants<Button>(panel).Single(x=>Equals(x.Content,english?"Select all matching files":"Выбрать все по фильтру")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(selected.SetEquals(new[]{a,b})&&Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(english?"Selected outside filter: 1":"Выбрано вне фильтра: 1")),
                "Filtered bulk selection did not preserve hidden files or selected an unfiltered row.");
            var confirmed=(StorageCleanupCandidate[])typeof(Shell).GetMethod("CleanupReviewSelection",Private).Invoke(window,new object[]{preview});
            Assert(new HashSet<StorageCleanupCandidate>(confirmed).SetEquals(new[]{a,b}),"Final reviewed selection omitted hidden approved paths.");
            string plan=(string)typeof(Shell).GetMethod("CleanupReviewDetail",Private).Invoke(window,new object[]{preview,confirmed});
            Assert(plan.Contains(a.Path)&&plan.Contains(b.Path)&&!plan.Contains(c.Path)&&plan.Contains(preview.BackupDirectory)&&
                plan.Contains(english?"14 days":"14 дней")&&export.IsEnabled,"Cleanup plan report omitted a hidden selected path or bound age/backup location, or included an unchecked path.");
            only.IsChecked=true;Pump();
            Descendants<Button>(panel).Single(x=>Equals(x.Content,english?"Clear matching files":"Снять выбор по фильтру")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(selected.SetEquals(new[]{a})&&files().Length==0,"Clear matching files removed hidden selection.");
            query.Text="";Pump();
            Assert(files().Length==1&&file(a.Path).IsChecked==true,"Selected-only filtering failed to reveal hidden approved file.");
            only.IsChecked=false;Pump();
            sort.SelectedItem=sort.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,"Date"));Pump();
            Assert(files().Select(x=>System.Windows.Automation.AutomationProperties.GetName(x)).SequenceEqual(new[]{a.Path,c.Path,b.Path}),
                "Modified-date sort did not order newest first.");
            sort.SelectedItem=sort.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,"Path"));Pump();
            Assert(files().Select(x=>System.Windows.Automation.AutomationProperties.GetName(x)).SequenceEqual(new[]{a.Path,b.Path,c.Path}),
                "Path sort did not preserve candidate identities.");
            sort.SelectedItem=sort.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,"Size"));Pump();
            if(english&&!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("WINLUMA_CAPTURE_CLEANUP_PREVIEW"))){
                file(b.Path).IsChecked=true;
                var heading=Descendants<TextBlock>(panel).Single(t=>t.Text=="File list filter");
                var viewport=Field<ScrollViewer>("scroll");
                window.UpdateLayout();
                viewport.ScrollToVerticalOffset(Math.Max(0,heading.TranslatePoint(new Point(0,0),panel).Y-235));
                Pump();
                CaptureHostedView("WINLUMA_CAPTURE_CLEANUP_PREVIEW","cleanup preview fixture");
                viewport.ScrollToTop();
            }
            selected.Clear();
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,null);
        }

        private static void CleanupScanBreakdown(bool english)
        {
            var candidate=CleanupFixture("winluma-breakdown-fixture.tmp","Temp",4096);
            var preview=(StorageCleanupPreview)Activator.CreateInstance(typeof(StorageCleanupPreview),Private,null,new object[]{new[]{candidate}},null);
            typeof(StorageCleanupPreview).GetProperty("TotalBytes").SetValue(preview,4096L,null);
            typeof(StorageCleanupPreview).GetProperty("BackupDirectory").SetValue(preview,Path.Combine(Path.GetTempPath(),"winluma-breakdown-backup"),null);
            var measured=HealthFixture<StorageCleanupCategorySummary>(new Dictionary<string,object>{
                {"Category","Temp"},{"WasScanned",true},{"ExaminedCount",12},{"CandidateCount",1},{"CandidateBytes",4096L},
                {"ExcludedCount",2},{"TooNewCount",3},{"UnsupportedCount",1},{"IneligibleSizeCount",1},{"VerificationFailureCount",1},
                {"TraversedDirectoryCount",3},{"TraversalFailureCount",2},{"IsLimited",true}
            });
            var notReached=HealthFixture<StorageCleanupCategorySummary>(new Dictionary<string,object>{{"Category","Shader"},{"WasScanned",false}});
            typeof(StorageCleanupPreview).GetProperty("CategorySummaries").SetValue(preview,new[]{measured,notReached},null);
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,preview);
            Call("Go","storage");Pump();var panel=Field<StackPanel>("body");
            Func<string,bool> text=value=>Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(value));
            Assert(text(english?"Observed results by category":"Результаты проверки по категориям")&&
                text(english?"Examined entries: 12 · Candidate files: 1 · Logical size: ":"Проверено элементов: 12 · Кандидатов: 1 · Логический размер: ")&&
                text(english?"Exact path exclusions: 2 · Too new: 3 · Unsupported or unsafe: 1":"Совпадения точных исключений: 2 · Слишком новые: 3 · Неподдерживаемые или небезопасные: 1")&&
                text(english?"Ineligible size: 1 · Unavailable or verification failures: 1":"Неподходящий размер: 1 · Недоступно или ошибки проверки: 1")&&
                text(english?"Directories queued: 3 · Traversal failures: 2 · Skipped (including traversal failures): 10":"Папок в очереди обхода: 3 · Ошибки обхода: 2 · Пропущено (с учётом ошибок обхода): 10"),
                "Category transparency metrics are missing or incorrectly labelled.");
            Assert(text(english?"Category scan stopped at the overall limit.":"Проверка категории прервана общим пределом.")&&
                text(english?"Category not reached: the overall scan limit was reached.":"Категория не проверена: достигнут общий предел сканирования."),
                "Incomplete category coverage was not distinguished from a completed category.");
            var missing=HealthFixture<StorageCleanupCategorySummary>(new Dictionary<string,object>{{"Category","Thumbnail"},{"WasScanned",true},{"RootMissing",true}});
            var fixturePanel=new StackPanel();
            Call("RenderCleanupCategorySummaries",fixturePanel,new[]{missing});
            Assert(Descendants<TextBlock>(fixturePanel).Any(t=>t.Text==(english?"Category folder was absent when checked.":"Папка категории отсутствовала при проверке.")),
                "An absent category root was not explicitly reported.");
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,null);
        }

        private static void CleanupMinimumAgeSelection(bool english)
        {
            Assert(Field<int>("cleanupMinimumAgeDays")==14,"The default cleanup minimum age must remain 14 days.");
            var file=CleanupFixture("winluma-age-fixture.tmp","Temp",4096);
            typeof(StorageCleanupCandidate).GetProperty("LastWriteUtc").SetValue(file,DateTime.UtcNow.AddDays(-45),null);
            var selected=Field<HashSet<StorageCleanupCandidate>>("cleanupSelected");
            var preview=(StorageCleanupPreview)Activator.CreateInstance(typeof(StorageCleanupPreview),Private,null,new object[]{new[]{file}},null);
            typeof(StorageCleanupPreview).GetProperty("TotalBytes").SetValue(preview,file.SizeBytes,null);
            typeof(StorageCleanupPreview).GetProperty("BackupDirectory").SetValue(preview,Path.Combine(Path.GetTempPath(),"winluma-age-backup"),null);
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,preview);
            selected.Add(file);
            Call("Go","storage");Pump();
            Func<StackPanel> panel=()=>Field<StackPanel>("body");
            Func<ComboBox> age=()=>Descendants<ComboBox>(panel()).Single(c=>System.Windows.Automation.AutomationProperties.GetName(c)==
                (english?"Minimum file age":"Минимальный возраст файлов"));
            Action<int> choose=days=>{var control=age();control.SelectedItem=control.Items.OfType<ComboBoxItem>().Single(i=>Equals(i.Tag,days));Pump();};
            Assert(age().IsEnabled&&age().Items.OfType<ComboBoxItem>().Select(i=>(int)i.Tag).SequenceEqual(new[]{14,30,90})&&
                Equals(((ComboBoxItem)age().SelectedItem).Tag,14)&&
                age().Items.OfType<ComboBoxItem>().All(i=>!String.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(i)))&&
                Field<CancellationTokenSource>("cleanupScan")==null,"Minimum age selector lacks accessible exact choices/default or started a scan.");
            Assert(Descendants<TextBlock>(panel()).Any(t=>t.Text==(english?"Minimum age in this scan: 14 days":"Минимальный возраст в этом сканировании: 14 дней")),
                "The preview does not show its bound default age.");
            choose(30);
            Assert(Field<int>("cleanupMinimumAgeDays")==30&&Field<StorageCleanupPreview>("cleanupPreview")==null&&selected.Count==0&&
                Field<CancellationTokenSource>("cleanupScan")==null&&Descendants<TextBlock>(panel()).Any(t=>t.Text==
                (english?"Minimum file age changed. Scan files again.":"Минимальный возраст изменён. Выполните новое сканирование.")),
                "Changing minimum age did not invalidate the prior preview and file selection.");
            Call("Go","storage");Pump();
            Assert(Equals(((ComboBoxItem)age().SelectedItem).Tag,30),"Selected minimum age was lost on rendering.");
            Call("ChangeCleanupMinimumAge",7,false);
            Assert(Field<int>("cleanupMinimumAgeDays")==30,"Unsupported weaker age was accepted by the UI.");
            var older=(StorageCleanupPreview)Activator.CreateInstance(typeof(StorageCleanupPreview),Private,null,
                new object[]{new[]{file},new[]{"Temp"},30},null);
            typeof(StorageCleanupPreview).GetProperty("TotalBytes").SetValue(older,file.SizeBytes,null);
            typeof(StorageCleanupPreview).GetProperty("BackupDirectory").SetValue(older,preview.BackupDirectory,null);
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,older);
            selected.Add(file);
            Call("Go","storage");Pump();
            Assert(Descendants<TextBlock>(panel()).Any(t=>t.Text==(english?"Minimum age in this scan: 30 days":"Минимальный возраст в этом сканировании: 30 дней")),
                "A stricter preview does not show its immutable age snapshot.");
            choose(90);
            Assert(Field<int>("cleanupMinimumAgeDays")==90&&Field<StorageCleanupPreview>("cleanupPreview")==null&&selected.Count==0,
                "Changing the threshold to 90 days retained a stale preview.");
            // A stale injected preview must show its actual scope and cannot enable review.
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,older);
            selected.Add(file);
            Call("Go","storage");Pump();
            Assert(Descendants<TextBlock>(panel()).Any(t=>t.Text==(english?"Minimum age in this scan: 30 days":"Минимальный возраст в этом сканировании: 30 дней"))&&
                !Descendants<Button>(panel()).Single(b=>Equals(b.Content,english?"Review and clean…":"Просмотр и очистка…")).IsEnabled,
                "A stale age-bound preview was relabelled or allowed cleanup review.");
            choose(14);
            Assert(Field<int>("cleanupMinimumAgeDays")==14&&Field<StorageCleanupPreview>("cleanupPreview")==null&&selected.Count==0&&
                Field<CancellationTokenSource>("cleanupScan")==null,"Returning to the default age retained a stale preview or launched a scan.");
        }

        private static StorageCleanupExclusionSnapshot CleanupExclusionFixture(bool available, string revision, StorageCleanupExclusion[] records)
        {
            var snapshot=new StorageCleanupExclusionSnapshot();
            foreach(var value in new Dictionary<string,object>{{"IsAvailable",available},{"Revision",revision},{"Records",records}})
                typeof(StorageCleanupExclusionSnapshot).GetProperty(value.Key).SetValue(snapshot,value.Value,null);
            return snapshot;
        }

        private static void CleanupBatchVerification(bool english)
        {
            string session=Guid.NewGuid().ToString("N");
            var removed=new StorageCleanupHistoryItem{SessionId=session,ItemId=Guid.NewGuid().ToString("N"),State="Removed",Path="fixture-original-a",BackupPath="fixture-backup-a"};
            var offline=new StorageCleanupHistoryItem{SessionId=session,ItemId=Guid.NewGuid().ToString("N"),State="BackupUnavailable",Path="fixture-original-b",ArchiveVolumeUnavailable=true};
            var released=new StorageCleanupHistoryItem{SessionId=session,ItemId=Guid.NewGuid().ToString("N"),State="Released",Path="fixture-released"};
            var rows=new[]{removed,offline,released};
            var selected=(StorageCleanupHistoryItem[])typeof(Shell).GetMethod("CleanupBatchCandidates",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{rows});
            Assert(selected.SequenceEqual(new[]{removed,offline}),"Session verification omitted unavailable retained archive or included released record.");
            var history=new StackPanel();Call("RenderCleanupHistorySession",history,rows);
            Assert(Descendants<Button>(history).Single(b=>Equals(b.Content,english?"Verify session backups…":"Проверить копии сеанса…")).IsEnabled,
                "Session archive verification should be enabled for valid retained records.");
            var verified=HealthFixture<StorageCleanupBatchVerificationItem>(new Dictionary<string,object>{
                {"ItemId",removed.ItemId},{"Path",removed.Path},{"State",StorageCleanupBatchVerificationState.RawAndPayloadVerified},{"Message","fixture verified"}});
            var unavailable=HealthFixture<StorageCleanupBatchVerificationItem>(new Dictionary<string,object>{
                {"ItemId",offline.ItemId},{"Path",offline.Path},{"State",StorageCleanupBatchVerificationState.Unavailable},{"Message","fixture unavailable"}});
            var result=HealthFixture<StorageCleanupBatchVerificationResult>(new Dictionary<string,object>{
                {"SessionId",session},{"Items",new[]{verified,unavailable}},{"SelectedCount",2},{"CompletedCount",2},{"IsCancelled",true}});
            var pending=new TaskCompletionSource<StorageCleanupBatchVerificationResult>();
            var source=new CancellationTokenSource();
            typeof(Shell).GetField("cleanupBatchRead",Private).SetValue(window,pending.Task);
            typeof(Shell).GetField("cleanupBatchCancellation",Private).SetValue(window,source);
            Call("Go","storage");Pump();var panel=Field<StackPanel>("body");
            Assert(!Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Scan files":"Сканировать файлы")).IsEnabled,
                "Session verification did not gate concurrent cleanup scan.");
            Call("CompleteCleanupBatchVerification",pending.Task,source);
            Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Cancel session verification":"Отменить проверку сеанса"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(source.IsCancellationRequested,"Session verification cancel did not signal the batch.");
            pending.SetResult(result);Pump();panel=Field<StackPanel>("body");
            Assert(Field<Task<StorageCleanupBatchVerificationResult>>("cleanupBatchRead")==null&&
                Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(removed.Path)&&t.Text.Contains(offline.Path)&&
                    t.Text.Contains(english?"Session verification cancelled.":"Проверка сеанса отменена.")),
                "Cancelled session verification did not display completed per-item results.");
            typeof(Shell).GetField("cleanupBatchResult",Private).SetValue(window,null);
        }

        private static void RestorePointSelection(bool english)
        {
            Call("Go","recovery");Pump();var panel=Field<StackPanel>("body");
            string refresh=english?"Refresh restore points":"Обновить точки восстановления";
            string create=english?"Create restore point…":"Создать точку восстановления…";
            Assert(Field<Task<RestorePointInventory>>("restorePointRead")==null&&
                Descendants<Button>(panel).Single(b=>Equals(b.Content,refresh)).IsEnabled&&
                !Descendants<Button>(panel).Single(b=>Equals(b.Content,create)).IsEnabled,"Restore point inventory must start explicitly and gate creation.");
            var point=new RestorePointInfo();
            foreach(var item in new Dictionary<string,object>{{"Sequence",42u},{"Description","Fixture restore point"},{"CreatedUtc",new DateTime(2026,1,2,3,4,5,DateTimeKind.Utc)},
                {"RawCreationTime","20260102030405.000000+000"},{"PointType",12u},{"EventType",100u}})
                typeof(RestorePointInfo).GetProperty(item.Key).SetValue(point,item.Value,null);
            var inventory=new RestorePointInventory();
            foreach(var item in new Dictionary<string,object>{{"Status",RestorePointInventoryStatus.Complete},{"ClientWindows",true},{"Administrator",true},{"Points",new[]{point}},{"ObservedUtc",new DateTime(2026,1,2,4,0,0,DateTimeKind.Utc)}})
                typeof(RestorePointInventory).GetProperty(item.Key).SetValue(inventory,item.Value,null);
            typeof(Shell).GetField("restorePointInventory",Private).SetValue(window,inventory);
            Call("Go","recovery");Pump();panel=Field<StackPanel>("body");
            Assert(Descendants<Button>(panel).Single(b=>Equals(b.Content,create)).IsEnabled&&
                Descendants<TextBlock>(panel).Any(t=>t.Text.Contains("Fixture restore point")&&t.Text.Contains("42")),"Complete eligible restore point inventory omitted exact records or creation gate.");
            if(english&&!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("WINLUMA_CAPTURE_RESTOREPOINT"))){
                var heading=Descendants<TextBlock>(panel).Single(t=>t.Text=="Windows restore points");
                var viewport=Field<ScrollViewer>("scroll");
                window.UpdateLayout();
                viewport.ScrollToVerticalOffset(Math.Max(0,heading.TranslatePoint(new Point(0,0),panel).Y-12));
                Pump();
                CaptureHostedView("WINLUMA_CAPTURE_RESTOREPOINT","System Restore point fixture");
                viewport.ScrollToTop();
            }
            typeof(RestorePointInventory).GetProperty("Status").SetValue(inventory,RestorePointInventoryStatus.Partial,null);
            Call("Go","recovery");Pump();panel=Field<StackPanel>("body");
            Assert(!Descendants<Button>(panel).Single(b=>Equals(b.Content,create)).IsEnabled,"Partial restore point inventory permits creation.");
            var result=new RestorePointCreationResult();
            typeof(RestorePointCreationResult).GetProperty("Status").SetValue(result,RestorePointCreationStatus.Unconfirmed,null);
            typeof(RestorePointCreationResult).GetProperty("Description").SetValue(result,"Fixture unconfirmed request",null);
            typeof(RestorePointCreationResult).GetProperty("ProviderCode").SetValue(result,0u,null);
            string report=(string)typeof(Shell).GetMethod("FormatRestorePointCreation",Private).Invoke(window,new object[]{result});
            Assert(report.Contains(english?"Restore point creation unconfirmed.":"Создание точки не подтверждено.")&&report.Contains("Fixture unconfirmed request"),
                "Provider success without readback falsely confirms creation.");
            typeof(Shell).GetField("restorePointInventory",Private).SetValue(window,null);
            var pending=new TaskCompletionSource<RestorePointInventory>();
            var source=new CancellationTokenSource();
            typeof(Shell).GetField("restorePointRead",Private).SetValue(window,pending.Task);
            typeof(Shell).GetField("restorePointCancellation",Private).SetValue(window,source);
            Call("Go","recovery");Pump();panel=Field<StackPanel>("body");
            Call("CompleteRestorePointRead",pending.Task,source);
            Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Cancel restore point read":"Отменить чтение точек"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(source.IsCancellationRequested,"Restore point read cancellation did not signal the provider.");
            typeof(RestorePointInventory).GetProperty("Status").SetValue(inventory,RestorePointInventoryStatus.Cancelled,null);
            pending.SetResult(inventory);Pump();panel=Field<StackPanel>("body");
            Assert(Field<Task<RestorePointInventory>>("restorePointRead")==null&&!Descendants<Button>(panel).Single(b=>Equals(b.Content,create)).IsEnabled,
                "Cancelled restore point inventory permits creation or retained its pending task.");
            typeof(Shell).GetField("restorePointInventory",Private).SetValue(window,null);
        }

        private static void CleanupExclusionsSelection(bool english)
        {
            var interrupted=HealthFixture<StorageCleanupResult>(new Dictionary<string,object>{
                {"StoppedForExclusionChange",true},{"Items",new StorageCleanupHistoryItem[0]},{"SelectedCount",2}});
            var interruptedReport=(string)typeof(Shell).GetMethod("FormatCleanupResult",Private).Invoke(window,new object[]{interrupted});
            Assert(interruptedReport.Contains(english?"further removal stopped":"дальнейшее удаление остановлено"),
                "Cleanup result does not identify the final exclusion-revision stop.");
            var file=CleanupFixture("winluma-exclusion-fixture.tmp","Temp",4096);
            var preview=(StorageCleanupPreview)Activator.CreateInstance(typeof(StorageCleanupPreview),Private,null,new object[]{new[]{file}},null);
            typeof(StorageCleanupPreview).GetProperty("TotalBytes").SetValue(preview,4096L,null);
            typeof(StorageCleanupPreview).GetProperty("BackupDirectory").SetValue(preview,Path.Combine(Path.GetTempPath(),"winluma-exclusion-backup"),null);
            var active=new StorageCleanupExclusion();
            foreach(var value in new Dictionary<string,object>{{"Path",file.Path+".protected"},{"RecordPath",file.Path+".json"},{"State","Active"},{"CanRemove",true}})
                typeof(StorageCleanupExclusion).GetProperty(value.Key).SetValue(active,value.Value,null);
            var blocked=new StorageCleanupExclusion();
            foreach(var value in new Dictionary<string,object>{{"Path",file.Path+".invalid"},{"RecordPath",file.Path+".invalid"},{"State","Unavailable"},{"CanRemove",false}})
                typeof(StorageCleanupExclusion).GetProperty(value.Key).SetValue(blocked,value.Value,null);
            var valid=CleanupExclusionFixture(true,preview.ExclusionRevision,new[]{active});
            typeof(Shell).GetField("cleanupExclusions",Private).SetValue(window,valid);
            typeof(Shell).GetField("cleanupPreview",Private).SetValue(window,preview);
            Field<HashSet<StorageCleanupCandidate>>("cleanupSelected").Add(file);
            Call("Go","storage");Pump();var panel=Field<StackPanel>("body");
            Assert(Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Exclude selected path…":"Исключить выбранный путь…")).IsEnabled==StorageCleanup.CanMutate,
                "Single selected path exclusion is missing or has incorrect privilege gating.");
            typeof(Shell).GetField("cleanupExclusions",Private).SetValue(window,CleanupExclusionFixture(true,"changed-fixture",new[]{active}));
            Call("Go","storage");Pump();panel=Field<StackPanel>("body");
            Assert(!Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Review and clean…":"Просмотр и очистка…")).IsEnabled&&
                !Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Exclude selected path…":"Исключить выбранный путь…")).IsEnabled,
                "A changed exclusion revision still permits acting on an old preview.");
            var unavailable=CleanupExclusionFixture(false,"unavailable-fixture",new[]{active,blocked});
            typeof(Shell).GetField("cleanupExclusions",Private).SetValue(window,unavailable);
            Call("Go","storage");Pump();panel=Field<StackPanel>("body");
            Assert(!Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Scan files":"Сканировать файлы")).IsEnabled&&
                !Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Review and clean…":"Просмотр и очистка…")).IsEnabled,
                "Unavailable exclusions must block scan and cleanup.");
            var history=new StackPanel();
            Call("RenderCleanupHistorySession",history,new[]{new StorageCleanupHistoryItem{State="Removed",Path=file.Path,BackupPath=file.Path+".gz",CanRestore=true}});
            Assert(Descendants<Button>(history).Single(b=>Equals(b.Content,english?"Restore…":"Восстановить…")).IsEnabled==StorageCleanup.CanMutate,
                "Unavailable exclusions incorrectly block existing cleanup recovery.");
            var list=Descendants<Expander>(panel).Single(e=>Convert.ToString(e.Header).StartsWith(english?"Manage exclusions":"Управление исключениями"));
            list.IsExpanded=true;Pump();
            Assert(Descendants<Button>(list).Count(b=>Equals(b.Content,english?"Remove exclusion…":"Удалить исключение…"))==1,
                "Only a safely reviewed exclusion may expose individual removal.");
            var pending=new TaskCompletionSource<StorageCleanupExclusionSnapshot>();
            var cancellation=new CancellationTokenSource();
            typeof(Shell).GetField("cleanupExclusionsRead",Private).SetValue(window,pending.Task);
            typeof(Shell).GetField("cleanupExclusionsCancellation",Private).SetValue(window,cancellation);
            Call("Go","storage");Pump();panel=Field<StackPanel>("body");
            Call("CompleteCleanupExclusionsRead",pending.Task,cancellation);
            Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Cancel exclusions read":"Отменить чтение исключений"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(cancellation.IsCancellationRequested,"Exclusions read could not be cancelled.");
            pending.SetResult(valid);Pump();panel=Field<StackPanel>("body");
            Assert(Field<StorageCleanupExclusionSnapshot>("cleanupExclusions")==null&&Field<Task<StorageCleanupExclusionSnapshot>>("cleanupExclusionsRead")==null&&
                Field<StorageCleanupPreview>("cleanupPreview")==null&&Field<HashSet<StorageCleanupCandidate>>("cleanupSelected").Count==0&&
                !Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Scan files":"Сканировать файлы")).IsEnabled,
                "Cancelled exclusions read accepted late data or retained stale preview.");
            typeof(Shell).GetField("cleanupExclusions",Private).SetValue(window,CleanupExclusionFixture(true,preview.ExclusionRevision,new StorageCleanupExclusion[0]));
            typeof(Shell).GetField("cleanupExclusionsNote",Private).SetValue(window,null);
        }

        private static void CleanupBackupVerification(bool english)
        {
            var original=CleanupFixture("winluma-verify-fixture.tmp","Temp",8192);
            var volumeId=new Guid("2c9145ad-835b-4b38-ac0a-3d862c928eb8");
            DateTime stamp=new DateTime(2026,1,2,3,4,5,DateTimeKind.Utc);
            var selected=new StorageCleanupHistoryItem{State="Restored",Path=original.Path,BackupPath=@"Q:\Winquora-Cleanup-fixture\backup.gz",
                ArchiveVolumeId=volumeId,ArchiveVolumeSerial=0x12345678,SizeBytes=8192,BackupBytes=72};
            typeof(StorageCleanupHistoryItem).GetProperty("CanVerifyBackup").SetValue(selected,true,null);
            var verified=new StorageCleanupHistoryItem{State="Restored",Path=selected.Path,BackupPath=selected.BackupPath,
                ArchiveVolumeId=volumeId,ArchiveVolumeSerial=0x12345678,SizeBytes=8192,BackupBytes=72,CanReleaseBackup=true};
            typeof(StorageCleanupHistoryItem).GetProperty("ArchiveVerified").SetValue(verified,true,null);
            typeof(StorageCleanupHistoryItem).GetProperty("RawArchiveHashVerified").SetValue(verified,true,null);
            typeof(StorageCleanupHistoryItem).GetProperty("VerifiedUtc").SetValue(verified,stamp,null);
            var format=typeof(Shell).GetMethod("FormatCleanupBackupVerification",Private);
            string report=(string)format.Invoke(window,new object[]{selected,verified,null});
            Assert(report.Contains(selected.Path)&&report.Contains(selected.BackupPath)&&report.Contains(volumeId.ToString("D"))&&
                report.Contains("2026-01-02 03:04:05")&&report.Contains(english?"Compressed archive SHA-256 matches the journal.":"SHA-256 сжатого архива соответствует журналу."),
                "Verified backup report is missing exact paths, volume, UTC or observed compressed hash.");
            typeof(StorageCleanupHistoryItem).GetProperty("RawArchiveHashVerified").SetValue(verified,false,null);
            report=(string)format.Invoke(window,new object[]{selected,verified,null});
            Assert(report.Contains(english?"Compressed archive SHA-256 is absent from the journal.":"В журнале отсутствует SHA-256 сжатого архива.")&&
                !report.Contains(english?"Compressed archive SHA-256 matches the journal.":"SHA-256 сжатого архива соответствует журналу."),
                "Legacy payload-only verification falsely claims compressed archive hash verification.");
            typeof(StorageCleanupHistoryItem).GetProperty("RawArchiveHashVerified").SetValue(verified,true,null);
            var failed=new StorageCleanupHistoryItem{State="BackupUnavailable",Path=selected.Path,ArchiveVolumeId=volumeId,
                ArchiveVolumeUnavailable=true,Message="Fixture archive unavailable"};
            report=(string)format.Invoke(window,new object[]{selected,failed,null});
            Assert(report.Contains(selected.Path)&&report.Contains("Fixture archive unavailable")&&report.Contains(volumeId.ToString("D"))&&
                report.Contains(english?"Backup integrity was not verified.":"Целостность копии не подтверждена.")&&
                !report.Contains(english?"Verified at (UTC): ":"Проверено (UTC): "),"Unavailable archive report falsely claims successful verification or hides the observed failure.");
            var corrupt=new StorageCleanupHistoryItem{State="BackupUnavailable",Path=selected.Path,BackupPath=selected.BackupPath,
                ArchiveVolumeId=volumeId,Message="Fixture archive SHA-256 mismatch"};
            report=(string)format.Invoke(window,new object[]{selected,corrupt,null});
            Assert(report.Contains(selected.BackupPath)&&report.Contains("Fixture archive SHA-256 mismatch")&&
                !report.Contains(english?"Verified at (UTC): ":"Проверено (UTC): "),"Corrupt archive report does not preserve the failure reason.");

            var pending=new TaskCompletionSource<StorageCleanupHistoryItem>();
            var cancellation=new CancellationTokenSource();
            typeof(Shell).GetField("cleanupReleaseReviewPath",Private).SetValue(window,selected.BackupPath);
            typeof(Shell).GetField("cleanupReleaseReviewRead",Private).SetValue(window,pending.Task);
            typeof(Shell).GetField("cleanupReleaseReviewCancellation",Private).SetValue(window,cancellation);
            typeof(Shell).GetField("cleanupArchiveVerificationOnly",Private).SetValue(window,true);
            Call("Go","storage");Pump();var panel=Field<StackPanel>("body");
            Assert(Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Verifying retained backup…":"Проверка сохранённой копии…")),
                "Ordinary backup verification is not visibly distinct from release review.");
            var history=new StackPanel();Call("RenderCleanupHistorySession",history,new[]{selected});
            Assert(!Descendants<Button>(history).Single(b=>Equals(b.Content,english?"Verify backup…":"Проверить копию…")).IsEnabled,
                "A pending backup verification permits a duplicate report request.");
            Call("CompleteCleanupBackupVerification",pending.Task,cancellation,Field<int>("revision"),selected);
            // Even contradictory release evidence in a fixture must remain an ordinary read-only report.
            pending.SetResult(verified);Pump();panel=Field<StackPanel>("body");
            Assert(Object.ReferenceEquals(Field<StorageCleanupHistoryItem>("cleanupBackupVerificationSelection"),selected)&&
                Object.ReferenceEquals(Field<StorageCleanupHistoryItem>("cleanupBackupVerificationResult"),verified)&&
                Field<Task<StorageCleanupHistoryItem>>("cleanupReleaseReviewRead")==null&&
                Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Backup verification result":"Результат проверки копии"))&&
                Descendants<TextBlock>(panel).Any(t=>t.Text.Contains("2026-01-02 03:04:05")),
                "Ordinary verification did not produce a transient read-only result.");
            typeof(Shell).GetField("cleanupBackupVerificationSelection",Private).SetValue(window,null);
            typeof(Shell).GetField("cleanupBackupVerificationResult",Private).SetValue(window,null);
            typeof(Shell).GetField("cleanupBackupVerificationFailure",Private).SetValue(window,null);

            var late=new TaskCompletionSource<StorageCleanupHistoryItem>();
            var cancel=new CancellationTokenSource();
            typeof(Shell).GetField("cleanupReleaseReviewPath",Private).SetValue(window,selected.BackupPath);
            typeof(Shell).GetField("cleanupReleaseReviewRead",Private).SetValue(window,late.Task);
            typeof(Shell).GetField("cleanupReleaseReviewCancellation",Private).SetValue(window,cancel);
            typeof(Shell).GetField("cleanupArchiveVerificationOnly",Private).SetValue(window,true);
            Call("Go","storage");Pump();panel=Field<StackPanel>("body");
            Call("CompleteCleanupBackupVerification",late.Task,cancel,Field<int>("revision"),selected);
            Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Cancel backup verification":"Отменить проверку архива"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(cancel.IsCancellationRequested,"Ordinary backup verification did not signal cancellation.");
            late.SetResult(verified);Pump();panel=Field<StackPanel>("body");
            Assert(Field<StorageCleanupHistoryItem>("cleanupBackupVerificationSelection")==null&&
                Field<StorageCleanupHistoryItem>("cleanupBackupVerificationResult")==null&&
                Field<Task<StorageCleanupHistoryItem>>("cleanupReleaseReviewRead")==null&&
                Field<CancellationTokenSource>("cleanupReleaseReviewCancellation")==null&&
                Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Backup verification cancelled.":"Проверка архива отменена."))&&
                !Descendants<TextBlock>(panel).Any(t=>t.Text==(english?"Backup verification result":"Результат проверки копии")),
                "Cancelled ordinary verification displayed a late verification result.");
            typeof(Shell).GetField("cleanupReleaseReviewNote",Private).SetValue(window,null);
        }

        private static T HealthFixture<T>(Dictionary<string,object> fields) where T:class,new()
        {
            var value=new T();
            foreach(var field in fields)typeof(T).GetProperty(field.Key).SetValue(value,field.Value,null);
            return value;
        }

        private static void LargeFileAllocationSelection(bool english)
        {
            var observed=HealthFixture<LargeFileGroup>(new Dictionary<string,object>{
                {"Path",@"T:\fixture\Observed"},{"SizeBytes",8192L},{"FileCount",3},{"AllocationBytes",4096L},
                {"AllocationObservedFiles",2},{"MultiLinkedFiles",1}});
            var unknown=HealthFixture<LargeFileGroup>(new Dictionary<string,object>{
                {"Path",@"T:\fixture\Unknown"},{"SizeBytes",4096L},{"FileCount",1},{"AllocationBytes",0L},
                {"AllocationObservedFiles",0},{"MultiLinkedFiles",0}});
            var snapshot=HealthFixture<LargeFileAssessment>(new Dictionary<string,object>{
                {"ExaminedBytes",12288L},{"ExaminedFiles",4},{"ExaminedAllocationBytes",4096L},{"AllocationObservedFiles",2},
                {"MultiLinkedFiles",1},{"LargestGroups",new[]{observed,unknown}},{"LimitReached",true}});
            var panel=new StackPanel();Call("RenderLargeFileUsage",panel,snapshot);
            Func<string,bool> text=value=>Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(value));
            string allocated=(string)typeof(Shell).GetMethod("CleanupSize",Private).Invoke(window,new object[]{4096L});
            string logical=(string)typeof(Shell).GetMethod("CleanupSize",Private).Invoke(window,new object[]{8192L});
            Assert(text(english?"Observed for 2 of 4 paths · Observed multi-linked paths: 1":"Данные по 2 из 4 путей · Обнаружено путей с несколькими ссылками: 1")&&
                text(english?"Observed for 2 of 3 paths · Observed multi-linked paths: 1":"Данные по 2 из 3 путей · Обнаружено путей с несколькими ссылками: 1")&&
                text((english?"Observed allocation: ":"Наблюдаемый выделенный объём: ")+allocated)&&
                text(english?"Allocation unavailable · Observed for 0 of 1 paths":"Выделенный объём недоступен · Данные по 0 из 1 путей"),
                "Large-file allocation coverage is missing or unknown allocation is shown as a measured zero.");
            Assert(text((english?"Logical size: ":"Логический размер: ")+logical)&&
                text(english?"Allocation is summed by observed path":"Выделенный объём суммируется по наблюдаемым путям")&&
                Descendants<ProgressBar>(panel).Any(p=>System.Windows.Automation.AutomationProperties.GetName(p).Contains(observed.Path)),
                "Large-file group display lacks logical-path semantics or accessible logical-size bar.");
            string status=(string)typeof(Shell).GetMethod("LargeFileScanStatus",Private).Invoke(window,new object[]{snapshot});
            Assert(status==(english?"Scan results are partial":"Анализ завершён частично"),"Limited large-file scan is presented as complete.");
        }

        private static void MaintenanceVerificationSelection(bool english)
        {
            string title=english?"Windows integrity":"Целостность Windows";
            string flags=english?"Check DISM flags":"Проверить флаги DISM";
            string full=english?"Full DISM scan":"Полная диагностика DISM";
            const string sfc="SFC /verifyonly";
            string cancel=english?"Cancel integrity check":"Отменить диагностику";
            Func<Border> card=()=>Field<StackPanel>("body").Children.OfType<Border>().Single(x=>Descendants<TextBlock>(x).Any(t=>t.Text==title));
            Func<string,Button> button=label=>Descendants<Button>(card()).Single(b=>Equals(b.Content,label));
            foreach(string page in new[]{"diagnostics","repair"})
            {
                Call("Go",page);Pump();
                Assert(Field<CancellationTokenSource>("maintenanceVerificationCancellation")==null&&
                    Field<ComponentHealthResult>("componentHealthResult")==null&&Field<FileSystemCheckResult>("systemFileVerificationResult")==null,
                    "Opening a maintenance page automatically started verification.");
                foreach(string label in new[]{flags,full,sfc})
                    Assert(button(label).IsEnabled==FileSystemCheck.Administrator&&
                        System.Windows.Automation.AutomationProperties.GetName(button(label))==label,
                        "Maintenance verification entry point has incorrect administrator or accessibility gate: "+label);
            }
            var component=HealthFixture<ComponentHealthResult>(new Dictionary<string,object>{
                {"Mode",ComponentHealthMode.FlagsOnly},{"Status",ComponentHealthStatus.Completed},{"Stage",ComponentHealthStage.Complete},
                {"Health",ComponentHealthState.Healthy},{"ObservedUtc",DateTime.UtcNow}});
            var files=(FileSystemCheckResult)Activator.CreateInstance(typeof(FileSystemCheckResult),true);
            foreach(var item in new Dictionary<string,object>{{"Outcome",FileSystemCheckOutcome.Completed},{"ProcessStarted",true},
                {"ProcessExited",true},{"ExitCode",0},{"OutputComplete",true},{"StandardOutput","fixture SFC output"}})
                typeof(FileSystemCheckResult).GetProperty(item.Key).SetValue(files,item.Value,null);
            typeof(Shell).GetField("componentHealthResult",Private).SetValue(window,component);
            typeof(Shell).GetField("systemFileVerificationResult",Private).SetValue(window,files);
            Call("Go","diagnostics");Pump();var view=card();
            Assert(Descendants<TextBlock>(view).Any(t=>t.Text.Contains(english?"DISM flags":"Флаги DISM")&&
                t.Text.Contains(english?"No recorded corruption flag":"Признак повреждения не зарегистрирован"))&&
                Descendants<TextBlock>(view).Any(t=>t.Text==(english?"SFC /verifyonly · Process completed":"SFC /verifyonly · Процесс завершён"))&&
                button(english?"View DISM report":"Показать отчёт DISM").IsEnabled&&button(english?"View SFC report":"Показать отчёт SFC").IsEnabled,
                "Observed diagnostic summaries or separate report buttons are missing.");
            Assert(SystemFileVerification.Report(files,english).Contains("fixture SFC output"),"SFC fixture report omitted observed output.");
            typeof(ComponentHealthResult).GetProperty("Mode").SetValue(component,ComponentHealthMode.FullScan,null);
            typeof(ComponentHealthResult).GetProperty("Health").SetValue(component,ComponentHealthState.Repairable,null);
            Call("Go","repair");Pump();view=card();
            Assert(Descendants<TextBlock>(view).Any(t=>t.Text.Contains(full)&&
                t.Text.Contains(english?"Repairable corruption reported":"Обнаружено устранимое повреждение")),
                "Full component scan result did not identify observed repairable state.");
            if(english&&!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("WINLUMA_CAPTURE_INTEGRITY")))
            {
                view.BringIntoView();Pump();
                CaptureHostedView("WINLUMA_CAPTURE_INTEGRITY","Windows integrity fixture");
            }
            var source=new CancellationTokenSource();
            var progress=HealthFixture<ComponentHealthProgress>(new Dictionary<string,object>{{"Current",3u},{"Total",8u}});
            typeof(Shell).GetField("maintenanceVerificationCancellation",Private).SetValue(window,source);
            typeof(Shell).GetField("maintenanceVerificationTitle",Private).SetValue(window,"Fixture integrity");
            typeof(Shell).GetField("componentHealthProgress",Private).SetValue(window,progress);
            Call("Go","diagnostics");Pump();Call("Go","repair");Pump();view=card();
            Assert(new[]{flags,full,sfc}.All(label=>!button(label).IsEnabled)&&
                Descendants<TextBlock>(view).Any(t=>t.Text.Contains(english?"Windows progress 3/8":"Прогресс Windows 3/8"))&&
                Descendants<ProgressBar>(view).Any(p=>Math.Abs(p.Value-37.5)<0.01&&
                    System.Windows.Automation.AutomationProperties.GetName(p)==(english?"Windows integrity progress":"Ход диагностики Windows")),
                "Pending maintenance verification did not gate commands or display observed progress.");
            button(cancel).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(source.IsCancellationRequested&&!button(cancel).IsEnabled&&new[]{flags,full,sfc}.All(label=>!button(label).IsEnabled)&&
                Descendants<TextBlock>(view).Any(t=>t.Text.Contains(english?"Cancellation requested. Wait for Windows to finish the call.":"Отмена запрошена. Дождитесь завершения вызова Windows.")),
                "Cancelling maintenance verification did not retain pending state and disabled actions.");
            typeof(Shell).GetField("maintenanceVerificationCancellation",Private).SetValue(window,null);
            typeof(Shell).GetField("componentHealthProgress",Private).SetValue(window,null);
            typeof(Shell).GetField("componentHealthResult",Private).SetValue(window,null);
            typeof(Shell).GetField("systemFileVerificationResult",Private).SetValue(window,null);
            source.Dispose();
            Call("Go","repair");Pump();
            Assert(new[]{flags,full,sfc}.All(label=>button(label).IsEnabled==FileSystemCheck.Administrator),"Idle maintenance controls did not recover.");
        }

        private static void StorageHealthSelection(bool english)
        {
            typeof(Shell).GetField("storageHealthSnapshot",Private).SetValue(window,null);
            typeof(Shell).GetField("storageHealthNote",Private).SetValue(window,null);
            Call("Go","storage");Pump();var panel=Field<StackPanel>("body");
            Assert(Field<Task<StorageHealthSnapshot>>("storageHealthRead")==null&&
                Descendants<Button>(panel).Any(b=>Equals(b.Content,english?"Check physical disks":"Проверить физические диски")&&b.IsEnabled),
                "Physical-disk health should start only on explicit request.");
            var counters=HealthFixture<StorageReliabilityCounters>(new Dictionary<string,object>{
                {"TemperatureCelsius",(byte)35},{"TemperatureMaxCelsius",(byte)70},{"WearPercent",(byte)17},{"PowerOnHours",(ushort)8192},
                {"ReadErrorsTotal",0UL},{"WriteErrorsTotal",42UL},{"WriteErrorsUncorrected",0UL}
            });
            var healthy=HealthFixture<StorageHealthDisk>(new Dictionary<string,object>{
                {"FriendlyName","Fixture NVMe"},{"SizeBytes",1099511627776UL},{"HealthStatus",(ushort)0},{"MediaType",(ushort)4},{"BusType",(ushort)17},
                {"OperationalStatus",new ushort[]{2,0xD006,65000}},{"ReliabilityState",StorageReliabilityState.Available},{"Reliability",counters}
            });
            var warning=HealthFixture<StorageHealthDisk>(new Dictionary<string,object>{
                {"FriendlyName","Fixture ambiguous"},{"HealthStatus",(ushort)1},{"ReliabilityState",StorageReliabilityState.Ambiguous},{"Reliability",counters}
            });
            var unknown=HealthFixture<StorageHealthDisk>(new Dictionary<string,object>{
                {"FriendlyName","Fixture unknown"},{"HealthStatus",(ushort)5},{"BusType",(ushort)0},{"MediaType",(ushort)0},
                {"ReliabilityState",StorageReliabilityState.NotReported}
            });
            var unavailable=HealthFixture<StorageHealthDisk>(new Dictionary<string,object>{
                {"ReliabilityState",StorageReliabilityState.IdentityMismatch}
            });
            var snapshot=HealthFixture<StorageHealthSnapshot>(new Dictionary<string,object>{
                {"CapturedUtc",DateTime.UtcNow},{"Disks",new[]{healthy,warning,unknown,unavailable}},{"IsPartial",true},{"InventoryError","TimedOut"}
            });
            typeof(Shell).GetField("storageHealthSnapshot",Private).SetValue(window,snapshot);
            Call("Go","storage");Pump();panel=Field<StackPanel>("body");
            Func<string,bool> hasText=text=>Descendants<TextBlock>(panel).Any(t=>t.Text.Contains(text));
            Assert(hasText(english?"Physical disk health":"Состояние физических дисков")&&
                hasText(english?"Windows-reported health: Healthy (0)":"Состояние по данным Windows: Исправен (0)")&&
                hasText(english?"Windows-reported health: Warning (1)":"Состояние по данным Windows: Предупреждение (1)")&&
                hasText(english?"Windows-reported health: Unknown (5)":"Состояние по данным Windows: Неизвестно (5)")&&
                hasText(english?"Windows-reported health: Unavailable":"Состояние по данным Windows: Недоступно"),
                "Physical-disk provider health statuses are missing or conflate unknown with unavailable.");
            Assert(hasText("SSD (4)")&&hasText("NVMe (17)")&&hasText("OK (2)")&&hasText("65000")&&
                hasText(english?"Ambiguous disk identity":"Неоднозначная идентификация диска")&&
                hasText(english?"Disk identity mismatch":"Идентификация диска изменилась"),
                "Physical-disk metadata and raw operational status are missing.");
            Assert(hasText(english?"Only partial data was collected.":"Получена только часть данных.")&&
                hasText(english?"The Windows storage provider timed out.":"Истекло время ожидания поставщика Windows."),
                "Partial provider result and timeout status are missing.");
            var expanders=Descendants<Expander>(panel).Where(e=>System.Windows.Automation.AutomationProperties.GetName(e).StartsWith(
                english?"Reliability counters ":"Показатели надёжности ")).ToArray();
            Assert(expanders.Length==1,"Reliability details must be available only for a uniquely verified report.");
            expanders[0].IsExpanded=true;Pump();
            Assert(hasText(english?"Temperature: 35 °C":"Температура: 35 °C")&&
                hasText(english?"Maximum operating temperature: 70 °C":"Макс. рабочая температура: 70 °C")&&
                hasText(english?"Device-reported wear: 17%":"Износ по данным устройства: 17%")&&
                hasText(english?"Total read errors: 0":"Ошибки чтения всего: 0")&&
                hasText(english?"Uncorrected read errors: Unavailable":"Неисправленные ошибки чтения: Недоступно"),
                "Reliability counters do not preserve reported values or distinguish missing values from zero.");
            if(english&&!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("WINLUMA_CAPTURE_STORAGE"))){
                var heading=Descendants<TextBlock>(panel).Single(t=>t.Text=="Physical disk health");
                var viewport=Field<ScrollViewer>("scroll");
                window.UpdateLayout();
                viewport.ScrollToVerticalOffset(Math.Max(0,heading.TranslatePoint(new Point(0,0),panel).Y-12));
                Pump();
                CaptureHostedView("WINLUMA_CAPTURE_STORAGE","physical-disk health fixture");
                viewport.ScrollToTop();
            }
            var toggle=Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Hide disk details":"Скрыть данные дисков"));
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!Field<bool>("storageHealthExpanded"),"Disk list did not collapse.");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(Field<bool>("storageHealthExpanded"),"Disk list did not expand.");

            var pending=new TaskCompletionSource<StorageHealthSnapshot>();
            var cancellation=new CancellationTokenSource();
            typeof(Shell).GetField("storageHealthRead",Private).SetValue(window,pending.Task);
            typeof(Shell).GetField("storageHealthCancellation",Private).SetValue(window,cancellation);
            Call("CompleteStorageHealthRead",pending.Task,cancellation);
            Call("Go","storage");Pump();panel=Field<StackPanel>("body");
            Assert(!Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Refresh physical disks":"Обновить данные дисков")).IsEnabled,
                "Pending disk read permits a duplicate refresh.");
            Call("Go","storage");Pump();panel=Field<StackPanel>("body");
            Assert(Object.ReferenceEquals(Field<Task<StorageHealthSnapshot>>("storageHealthRead"),pending.Task),"Rendering started another disk read.");
            Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Cancel disk check":"Отменить проверку дисков"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(cancellation.IsCancellationRequested&&hasText(english?"Cancelling disk check…":"Отмена проверки дисков…"),
                "Disk check cancellation did not signal the pending request.");
            var cancelled=HealthFixture<StorageHealthSnapshot>(new Dictionary<string,object>{
                {"CapturedUtc",DateTime.UtcNow},{"Disks",new[]{healthy}},{"IsPartial",true},{"IsCancelled",true}
            });
            pending.SetResult(cancelled);Pump();panel=Field<StackPanel>("body");
            Assert(Field<Task<StorageHealthSnapshot>>("storageHealthRead")==null&&Field<CancellationTokenSource>("storageHealthCancellation")==null&&
                Object.ReferenceEquals(Field<StorageHealthSnapshot>("storageHealthSnapshot"),cancelled)&&hasText(english?"Disk check cancelled.":"Проверка дисков отменена."),
                "Cancelled partial result was discarded or the read was retained.");
            Assert(Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Refresh physical disks":"Обновить данные дисков")).IsEnabled,
                "Disk check cannot be refreshed after cancellation.");
            typeof(Shell).GetField("storageHealthSnapshot",Private).SetValue(window,null);
            typeof(Shell).GetField("storageHealthNote",Private).SetValue(window,null);
        }

        private static void ServiceInventory(bool english)
        {
            typeof(Shell).GetField("serviceQuery",Private).SetValue(window,String.Empty);
            typeof(Shell).GetField("serviceFilter",Private).SetValue(window,0);
            Call("Go","services");
            var panel=Field<StackPanel>("body");
            var timer=Stopwatch.StartNew();ListBox list=null;
            while(list==null&&timer.Elapsed.TotalSeconds<90)
            {
                Pump();
                list=Descendants<ListBox>(panel).FirstOrDefault(b=>System.Windows.Automation.AutomationProperties.GetName(b)==(english?"Services":"Службы"));
                if(list==null)Thread.Sleep(30);
            }
            Assert(list!=null&&list.Items.Count>0,"Service inventory is missing.");
            Assert(list.Items.OfType<ListBoxItem>().All(i=>!String.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(i))),"Service row accessibility labels are missing.");
            var search=Descendants<TextBox>(panel).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)==(english?"Search services":"Поиск служб"));
            var manageableFilter=Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"Manageable":"Дополнительные"));
            var allFilter=Descendants<Button>(panel).Single(b=>Equals(b.Content,english?"All services":"Все службы"));
            search.Text="winluma-ui-nonexisting-service-placeholder";Pump();
            Assert(list.Items.Count==0,"Service search did not filter the inventory.");
            search.Text="EventLog";Pump();
            var eventLog=list.Items.OfType<ListBoxItem>().Single(i=>((ServiceEntry)i.Tag).Name=="EventLog");
            list.SelectedItem=eventLog;Pump();
            Assert(!((ServiceEntry)eventLog.Tag).Supported,"Protected Windows Event Log service was marked manageable.");
            var details=(StackPanel)panel.Children[panel.Children.IndexOf(list)+1];
            Assert(Descendants<TextBlock>(details).Any(t=>t.Text.StartsWith(english?"Recommendation: ":"Рекомендация: ")),"Service recommendation missing.");
            Assert(!Descendants<Button>(details).Any(b=>new[]{"Automatic","Automatic (delayed)","Manual","Disabled","Restore original startup mode","Автоматически","Автоматически (отложенный запуск)","Вручную","Отключена","Восстановить исходный тип запуска","Start service","Stop service","Restore original runtime state","Запустить службу","Остановить службу","Восстановить исходное состояние службы"}.Contains(b.Content as string)),"A protected service offered mutating controls.");
            string eventLabel=english?"Recent service events":"Последние события службы";
            Assert(Descendants<Button>(details).Any(b=>Equals(b.Content,eventLabel)&&System.Windows.Automation.AutomationProperties.GetName(b)==eventLabel),
                "Protected services retain the accessible read-only recent-event diagnostic.");
            string dependencyLabel=english?"Dependency details":"Сведения о зависимостях";
            Assert(Descendants<Button>(details).Any(b=>Equals(b.Content,dependencyLabel)&&b.IsEnabled&&
                System.Windows.Automation.AutomationProperties.GetName(b)==dependencyLabel),
                "Protected services retain the accessible read-only dependency view from the observed inventory.");
            string triggerLabel=english?"Trigger details":"Сведения о триггерах";
            Assert(Descendants<Button>(details).Any(b=>Equals(b.Content,triggerLabel)&&b.IsEnabled&&
                System.Windows.Automation.AutomationProperties.GetName(b)==triggerLabel),
                "Protected services retain the accessible read-only trigger view.");
            string failureLabel=english?"Failure policy":"Политика восстановления службы";
            Assert(Descendants<Button>(details).Any(b=>Equals(b.Content,failureLabel)&&b.IsEnabled&&
                System.Windows.Automation.AutomationProperties.GetName(b)==failureLabel),
                "Protected services retain the accessible read-only recovery policy view.");
            Assert(!Descendants<Button>(details).Any(b=>Equals(b.Content,english?"Review recovery readiness":"Проверить готовность восстановления")),
                "Protected service received a review for an unsupported journal scope.");
            search.Clear();manageableFilter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
            Assert(list.Items.OfType<ListBoxItem>().All(i=>((ServiceEntry)i.Tag).Supported),"Manageable-only service filter included protected services.");
            allFilter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        private static void RuntimeServiceSelection(bool english)
        {
            var config=new ServiceSnapshot{Name="MapsBroker",DisplayName="Fixture only",BinaryPath=@"C:\Windows\System32\svchost.exe",
                Account="LocalSystem",LoadGroup="",Dependencies=new string[0],ServiceType=0x10,ErrorControl=1,Mode=ServiceStartupMode.Manual};
            var stopped=new ServiceRuntimeObservation{State=ServiceRuntimeState.Stopped};
            var running=new ServiceRuntimeObservation{State=ServiceRuntimeState.Running,CanStop=true,ProcessId=1,ProcessCreationFileTime=1};
            var entry=new ServiceEntry{Name=config.Name,DisplayName=config.DisplayName,State="Stopped",Supported=true,Configuration=config,
                Dependents=new string[0],RuntimeObservation=stopped};
            var detail=new StackPanel();
            Func<string,bool> button=label=>Descendants<Button>(detail).Any(b=>Equals(b.Content,label));
            string start=english?"Start service":"Запустить службу",stop=english?"Stop service":"Остановить службу",restore=english?"Restore original runtime state":"Восстановить исходное состояние службы";
            string review=english?"Review recovery readiness":"Проверить готовность восстановления";
            Call("ShowServiceDetail",detail,entry,true);
            Assert(button(start)&&!button(stop)&&!button(restore)&&!button(review),"A supported stopped service without a journal should offer only the runtime start action.");
            Assert(Descendants<Button>(detail).Any(b=>System.Windows.Automation.AutomationProperties.GetName(b)==
                (english?"Inspect file signature ":"Проверить подпись файла ")+config.BinaryPath),"Service file signature action did not retain its exact path.");
            entry.State="Running";entry.RuntimeObservation=running;detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(button(stop)&&!button(start),"A supported running service should offer only the runtime stop action.");
            entry.RuntimeBackup=new ServiceRuntimeBackup{Version=1,Id=Guid.NewGuid().ToString("N"),Configuration=config,Original=stopped,
                Target=ServiceRuntimeState.Running,VerifiedTarget=running};
            detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(button(restore)&&!button(start)&&!button(stop)&&!button(english?"Automatic":"Автоматически"),"Pending runtime recovery must block unrelated service changes.");
            Assert(Descendants<Button>(detail).Any(b=>Equals(b.Content,review)&&b.IsEnabled&&
                System.Windows.Automation.AutomationProperties.GetName(b)==review),"Recorded service recovery offers an accessible read-only readiness review.");
            entry.RuntimeBackup.Version=2;entry.RuntimeBackup.RestorePending=true;
            detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(!button(restore)&&!button(start)&&!button(stop),"An unconfirmed inverse runtime request must not offer another service control.");
            Assert(button(review),"An unconfirmed inverse runtime request retains the read-only review.");
            entry.State="Stopped";entry.RuntimeObservation=stopped;detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(button(restore)&&!button(start)&&!button(stop),"Observed original runtime state permits journal finalization only.");
            entry.State="Running";entry.RuntimeObservation=running;
            entry.RuntimeBackup=null;entry.Backup=new ServiceBackup{Version=1,Id=Guid.NewGuid().ToString("N"),Original=config,Target=ServiceStartupMode.Automatic};
            detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(!button(start)&&!button(stop)&&!button(restore),"Pending startup recovery must block runtime changes.");
            string startupRestore=english?"Restore original startup mode":"Восстановить исходный тип запуска";
            var automatic=new ServiceSnapshot{Name=config.Name,DisplayName=config.DisplayName,BinaryPath=config.BinaryPath,
                Account=config.Account,LoadGroup=config.LoadGroup,Dependencies=new string[0],ServiceType=config.ServiceType,ErrorControl=config.ErrorControl,
                Mode=ServiceStartupMode.Automatic};
            entry.Configuration=automatic;detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(!button(startupRestore)&&!button(start)&&!button(stop),"Legacy unverified startup target cannot offer automatic reverse control.");
            Assert(button(review),"Legacy unverified startup target retains the read-only review.");
            entry.Backup.Version=2;entry.Backup.VerifiedTarget=true;detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(button(startupRestore),"Verified startup target offers an explicit rollback review.");
            entry.Backup.RestorePending=true;detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(!button(startupRestore),"Ambiguous inverse startup change cannot offer another rollback.");
            entry.Configuration=config;detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(button(startupRestore),"Observed original startup configuration permits journal finalization.");
            entry.Backup=null;entry.Dependents=new[]{"FixtureDependent"};detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(!button(start)&&!button(stop)&&!button(review),"Dependent services suppress runtime changes while no journal is recorded.");
            entry.Dependents=new string[0];config.ServiceType=0x20;entry.Configuration=config;entry.RuntimeObservation=running;entry.State="Running";
            detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(!button(start)&&!button(stop),"Shared service hosts cannot be controlled by runtime actions.");
            entry.RuntimeBackup=new ServiceRuntimeBackup{Version=1,Id=Guid.NewGuid().ToString("N"),Configuration=config,Original=stopped,
                Target=ServiceRuntimeState.Running,VerifiedTarget=running};
            detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(!button(restore)&&button(review),"Legacy shared-host target exposes review without inverse control.");
            entry.RuntimeObservation=stopped;entry.State="Stopped";detail.Children.Clear();Call("ShowServiceDetail",detail,entry,true);
            Assert(button(restore)&&!button(start)&&!button(stop),"Legacy shared-host observed original permits explicit journal finalization.");
            entry.RuntimeBackup=null;
            entry.Supported=false;entry.Error="Fixture journal unavailable";detail.Children.Clear();Call("ShowServiceDetail",detail,entry,false);
            Assert(button(review)&&!button(start)&&!button(stop),"A supported catalog name with an unreadable journal retains read-only review under normal rights.");
        }

        [STAThread]
        public static int Main()
        {
            string profileData=Path.Combine(Path.GetTempPath(),"WSM-ui-profiles-"+Guid.NewGuid().ToString("N"));
            string historyData=Path.Combine(profileData,"test-history");
            var library=typeof(ProfileLibrary).GetField("Data",BindingFlags.Static|BindingFlags.NonPublic);
            object originalData=library.GetValue(null);
            var historyStore=typeof(ProfileEngine).GetField("Data",BindingFlags.Static|BindingFlags.NonPublic);
            object originalHistory=historyStore.GetValue(null);
            try
            {
                library.SetValue(null,profileData);
                historyStore.SetValue(null,historyData);
                ProfileLibrary.Save("UI fixture",new[]{"extensions","hidden"});
                DriverCommandIdentities();
                var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                window = new Shell {
                    ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = SystemParameters.VirtualScreenLeft - 1400, Top = SystemParameters.VirtualScreenTop
                };
                window.Show();
                var emptyCleanupPreview=(StorageCleanupPreview)Activator.CreateInstance(typeof(StorageCleanupPreview),Private,null,
                    new object[]{new StorageCleanupCandidate[0]},null);
                typeof(Shell).GetField("cleanupExclusions",Private).SetValue(window,
                    CleanupExclusionFixture(true,emptyCleanupPreview.ExclusionRevision,new StorageCleanupExclusion[0]));
                NavigationSmoke();
                var clock = Stopwatch.StartNew();
                var inventory = Field<Dictionary<string,string>>("cache");
                while (!inventory.Keys.Any(k => k.StartsWith("home/")) && clock.Elapsed.TotalSeconds < 180)
                {
                    Pump();
                    Thread.Sleep(45);
                }
                Assert(inventory.Any(kv => kv.Key.StartsWith("home/") && kv.Value.Contains("Windows")), "Dashboard inventory did not finish.");
                clock.Restart();
                while(!Descendants<TextBlock>(Field<StackPanel>("body")).Any(t=>t.Text=="Local scan results"||t.Text=="Результаты локальной проверки")&&clock.Elapsed.TotalSeconds<180)
                {
                    Pump();Thread.Sleep(45);
                }
                Assert(Field<System.Threading.Tasks.Task<HomeAssessment>>("homeAssessmentTask")!=null&&Field<System.Threading.Tasks.Task<HomeAssessment>>("homeAssessmentTask").Status==System.Threading.Tasks.TaskStatus.RanToCompletion,"Local home assessment did not finish.");
                var results=Descendants<TextBlock>(Field<StackPanel>("body")).Select(t=>t.Text).ToArray();
                Assert(results.Any(t=>t=="Local scan results"||t=="Результаты локальной проверки")&&results.Any(t=>t.Contains("Devices with problems")||t.Contains("Проблемных устройств"))&&results.Any(t=>t.Contains("Startup entries")||t.Contains("Записи автозагрузки"))&&results.Any(t=>t.Contains("10%")||t.Contains("local cache")||t.Contains("локальном кэше")),"Local dashboard results or count labels missing.");
                var protection=new HomeAssessment{Windows="Test",DevicesWithProblems=0,MissingDrivers=0,StartupEntries=0,FreeGiB=25,
                    LowSpaceVolumes=0,CachedUpdates=0,OptionalApps=0,RecentErrors=0,AntivirusHealth=0,FirewallHealth=0};
                Assert(!protection.Incomplete && protection.AttentionCount==0,"Healthy provider state misclassified.");
                protection.FirewallHealth=1;
                Assert(protection.Incomplete,"Unmonitored firewall looks healthy.");
                protection.FirewallHealth=0;protection.AntivirusHealth=3;
                Assert(protection.AttentionCount==1,"Snoozed protection omitted.");
                var assessmentPanel=new StackPanel();
                Call("ShowHomeState",assessmentPanel,new HomeAssessment{DevicesWithProblems=5,MissingDrivers=2});
                Assert(Descendants<TextBlock>(assessmentPanel).Any(t=>t.Text.Contains("5 ") && t.Text.Contains(" 2")),
                    "Device and missing-driver counts must remain distinct.");
                assessmentPanel.Children.Clear();
                Call("ShowHomeState",assessmentPanel,new HomeAssessment());
                Assert(Descendants<TextBlock>(assessmentPanel).Any(t=>t.Text.Contains("Insufficient data")||t.Text.Contains("Недостаточно данных")),
                    "Unknown diagnostics must never show a healthy PC.");
                string[] pages = {"profiles","optimization","tweaks","software","recovery","drivers","diagnostics","storage","network","security","apps","startup","services","privacy","repair","settings","home"};
                foreach (var page in pages)
                {
                    var help=typeof(Shell).GetMethod("PageHelp",BindingFlags.Static|BindingFlags.NonPublic);
                    var ru=(string)help.Invoke(null,new object[]{page,false});
                    var enHelp=(string)help.Invoke(null,new object[]{page,true});
                    Assert(ru.Length>30&&enHelp.Length>30&&ru!=enHelp,"Missing contextual help for "+page);
                    Call("Go", page);
                    Pump();
                    window.UpdateLayout();
                    Assert(Field<StackPanel>("body").Children.Count >= 2, "Missing content: " + page);
                    if(page=="settings" && ReleaseEngine.Version.StartsWith("1.",StringComparison.Ordinal))
                        Assert(Descendants<TextBlock>(Field<StackPanel>("body")).Any(t=>t.Text.Contains(ReleaseEngine.Version)),
                            "Installed version missing from preferences.");
                    if(page=="settings")
                        Assert(Descendants<TextBlock>(Field<StackPanel>("body")).Any(t=>
                            t.Text.Contains("Last successful check") || t.Text.Contains("Последняя успешная проверка")),
                            "Missing update history in settings.");
                    var active = Field<Dictionary<string,CancellationTokenSource>>("cancellation");
                    foreach (var item in active.Where(kv => kv.Key.StartsWith(page + "/")).ToArray()) item.Value.Cancel();
                }
                foreach (bool english in new[] {false, true})
                {
                    typeof(Shell).GetField("en", Private).SetValue(window, english);
                    typeof(Shell).GetField("light", Private).SetValue(window, english);
                    Call("Build");
                    Call("Go", "profiles");
                    var search = Field<TextBox>("search");
                    search.Text = english ? "file extensions" : "расширения";
                    Pump();
                    Assert(Field<StackPanel>("body").Children.OfType<Button>().Any(), "Global settings search returned no results.");
                    search.Clear();
                    typeof(Shell).GetField("welcomed",Private).SetValue(window,true);
                    Call("Go","home");Pump();
                    clock.Restart();
                    while(!Descendants<TextBlock>(Field<StackPanel>("body")).Any(t=>t.Text==(english?"Local scan results":"Результаты локальной проверки"))&&clock.Elapsed.TotalSeconds<120){Pump();Thread.Sleep(80);}
                    Assert(clock.Elapsed.TotalSeconds<120,"Dashboard did not finish in the selected language.");
                    CaptureHostedView(english?"WINLUMA_HOME_LIGHT":"WINLUMA_HOME_DARK","home dashboard");
                    Call("Go","profiles");Pump();
                    var rowMethod=typeof(Shell).GetMethod("OptionalAppRow",Private);
                    foreach(string item in new[]{"Clipchamp","Feedback Hub"}){
                        var opt=new OptionalAppInfo{Label=item,Name=item=="Clipchamp"?"Clipchamp.Clipchamp":"Microsoft.WindowsFeedbackHub",State="Removable",FullName="fixture",Family="fixture"};
                        var row=(FrameworkElement)rowMethod.Invoke(window,new object[]{opt,english});
                        Assert(Descendants<TextBlock>(row).Any(x=>x.Text==SystemEngine.OptionalAppPurpose(opt.Name,english)),"Missing package purpose.");
                        var remove=Descendants<Button>(row).Single();
                        Assert(System.Windows.Automation.AutomationProperties.GetName(remove).Contains(item),"Ambiguous app removal.");
                        opt.State="Blocked";
                        row=(FrameworkElement)rowMethod.Invoke(window,new object[]{opt,english});
                        Assert(!Descendants<Button>(row).Any(),"Protected app offered removal.");
                    }
                    OptimizationSelection(english);
                    CleanupSelection(english);
                    CleanupCategoryAndCancellation(english);
                    CleanupCrashDumpOptIn(english);
                    CleanupMinimumAgeSelection(english);
                    CleanupCandidateFiltering(english);
                    StartupFolderSelection(english);
                    ScheduledStartupTaskSelection(english);
                    CleanupScanBreakdown(english);
                    CleanupExclusionsSelection(english);
                    RestorePointSelection(english);
                    CleanupBatchVerification(english);
                    CleanupBackupVerification(english);
                    StorageHealthSelection(english);
                    LargeFileAllocationSelection(english);
                    MaintenanceVerificationSelection(english);
                    ServiceInventory(english);
                    RuntimeServiceSelection(english);
                    DriverSelection(english);
                    VendorSelection(english);
                    UnifiedDriverSelection(english);
                    Call("Go", "software");
                    Assert(Field<StackPanel>("body").Children.Count >= 4, "Missing software catalog.");
                }
                Assert(!Directory.Exists(historyData),"Read-only UI initialization created a profile history directory.");
                window.Close();
                application.Shutdown();
                Console.WriteLine("PASS: live Windows dashboard, 17 pages, RU/EN search, light and dark layouts, saved profiles, optimization and privacy selection, service inventory/protection, cleanup and category selection, physical-disk health fixtures, recovery navigation, developer package catalog, local/WUA/vendor batch selection, queue limits and rollback history (no installation or real setting changes).");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.GetBaseException());
                return 1;
            }
            finally{
                library.SetValue(null,originalData);
                historyStore.SetValue(null,originalHistory);
                if(Directory.Exists(profileData))Directory.Delete(profileData,true);
            }
        }
    }
}
